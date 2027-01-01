using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using ClientPathfinder = GameServer.Core.World.ClientPathfinder;
using DamageConversion = GameServer.Core.World.DamageConversion;
using DamageModel = GameServer.Core.World.DamageModel;
using DamageType = GameServer.Core.World.DamageType;
using DamageTypes = GameServer.Core.World.DamageTypes;
using DamagePacket = GameServer.Core.World.DamagePacket;

public static partial class Game
{
    // All of these subsets share one roster checkpoint. Ordinary admissions extend it in place.
    // Rebuild once on a reload or an unobserved mutation (buried actors, transfers, replacements).
    static readonly Store<GameArea, MonsterRoster> Rosters = new();

    internal sealed class MonsterRoster
    {
        public readonly SortedDictionary<uint, SpawnedMonster> Atlas = [], Summons = [], EssenceCasters = [], Degen = [];
        readonly List<(uint Id, SpawnedMonster Monster, MonsterModSet Mods, bool Counted)> members = [];
        readonly HashSet<uint> retired = [];
        public List<(uint Id, SpawnedMonster Monster, MonsterModSet Mods, bool Counted)> Members
        {
            get
            {
                if (retired.Count > 0) Compact();
                return members;
            }
        }

        void Compact()
        {
            members.RemoveAll(entry => retired.Contains(entry.Id));
            retired.Clear();
        }

        public readonly HashSet<uint> Counted = [], Changed = [];
        // Held by reference across rebuilds: a shattered or consumed corpse leaves the area's table before its
        // summoner is charged (MonsterSummons.cs TickMonsterLifeShares).
        public readonly List<SpawnedMonster> LifeShareMinions = [];
        public readonly List<LifeShareKill> LifeShareKills = [];
        int version = -1, dormant;
        public readonly HashSet<uint> DormantLiving = [];
        public int HeldCount = -1, HeldLiving;
        public double NextExpiry = double.PositiveInfinity;
        // The buried ones' own: the frame's rebuild of NextExpiry reads the risen members only.
        public double DormantNextExpiry = double.PositiveInfinity;

        public void Sync(GameArea area)
        {
            if (version != area.MonstersVersion) RetireDeaths(area);
            if (version == area.MonstersVersion && members.Count - retired.Count == area.Monsters.Count)
            {
                if (dormant != area.DormantRoster.Version) SyncDormant(area);
                return;
            }
            Atlas.Clear();
            Summons.Clear();
            EssenceCasters.Clear();
            Degen.Clear();
            members.Clear();
            retired.Clear();
            Counted.Clear();
            Changed.Clear();
            NextExpiry = double.PositiveInfinity;
            foreach (var (id, m) in area.Monsters) Add(id, m);
            version = area.MonstersVersion;
            SyncDormant(area);
        }

        // Shatter removes the actor in the death commit. A version delta equal to the
        // population drop can only contain removals. Consume known deaths by id and
        // compact the ordered list once when movement next needs it. Any unmatched
        // mutation (replacement, transfer, etc.) falls through to the normal rebuild.
        void RetireDeaths(GameArea area)
        {
            int removed = area.MonstersVersion - version;
            if (removed <= 0 || removed != members.Count - retired.Count - area.Monsters.Count
                || Changed.Count < removed) return;
            foreach (uint id in Changed)
            {
                if (!Counted.Contains(id) || area.Monsters.ContainsKey(id)) continue;
                Changed.Remove(id);
                Counted.Remove(id);
                Atlas.Remove(id);
                Summons.Remove(id);
                EssenceCasters.Remove(id);
                Degen.Remove(id);
                retired.Add(id);
                version++;
                if (version == area.MonstersVersion) break;
            }
        }

        void SyncDormant(GameArea area)
        {
            dormant = area.DormantRoster.Version;
            DormantLiving.Clear();
            DormantNextExpiry = double.PositiveInfinity;
            foreach (var (id, m) in area.DormantRoster)
            {
                if (!m.Dead) DormantNextExpiry = Math.Min(DormantNextExpiry, m.ExpiresAt);
                Player.TrackMonsterLife(id, m, Changed);
                if (MonsterLiving(m)) DormantLiving.Add(id);
            }
        }

        public void Admit(GameArea area, uint id, SpawnedMonster m)
        {
            if (version + 1 == area.MonstersVersion && members.Count - retired.Count + 1 == area.Monsters.Count
                && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m))
            {
                Add(id, m);
                version++;
            }
            else if (version == area.MonstersVersion && dormant + 1 == area.DormantRoster.Version
                && ReferenceEquals(area.DormantRoster.GetValueOrDefault(id), m))
            {
                dormant++;
                if (!m.Dead) DormantNextExpiry = Math.Min(DormantNextExpiry, m.ExpiresAt);
                Player.TrackMonsterLife(id, m, Changed);
                if (MonsterLiving(m)) DormantLiving.Add(id); else DormantLiving.Remove(id);
            }
        }

        void Add(uint id, SpawnedMonster m)
        {
            if (retired.Contains(id)) Compact();
            bool counted = MonsterLiving(m);
            if (members.Count == 0 || members[^1].Id < id) members.Add((id, m, m.Mods, counted));
            else
            {
                int at = members.Count;
                while (at > 0 && members[at - 1].Id > id) at--;
                members.Insert(at, (id, m, m.Mods, counted));
            }
            Player.TrackMonsterLife(id, m, Changed);
            if (counted) Counted.Add(id);
            if (AtlasBosses.IsBoss(m.Variety)) Atlas[id] = m;
            if (MonsterSummonParents.TryGetValue(m, out _)) Summons[id] = m;
            if (!m.Dead) NextExpiry = Math.Min(NextExpiry, m.ExpiresAt);
            if (m.LifeShare is not null && !LifeShareMinions.Contains(m)) LifeShareMinions.Add(m);
            if (m.LifeShareKillPending) ListShareKill(id, m);
            IndexMods(id, m);
        }

        // Its own method: a lambda over `m` in Add would allocate its closure for every monster added.
        void ListShareKill(uint id, SpawnedMonster m)
        {
            if (!LifeShareKills.Exists(k => ReferenceEquals(k.Body, m))) LifeShareKills.Add(new(id, m));
        }

        public void IndexMods(uint id, SpawnedMonster m)
        {
            if (EssenceKaruiModHash is ushort hash && HasMod(m.Mods, hash)) EssenceCasters[id] = m;
            else EssenceCasters.Remove(id);
            if (m.Mods.Effects[Stat.BaseChaosDamagePctOfMaximumLifeTakenPerMinute] > 0) Degen[id] = m;
            else Degen.Remove(id);
        }
    }

    internal static MonsterRoster Roster(GameArea area)
    {
        var roster = Rosters.GetOrCreateValue(area);
        roster.Sync(area);
        return roster;
    }

    // Camp guards held in EntranceGrace while the Act 2 bandit leader waits for the kill/help decision.
    static readonly RuleTable<GameArea, HashSet<SpawnedMonster>> HeldBanditGuards = new();

    // Cached level-scaled native stats for ordinary monster skills (avoids re-interpolating per monster in a pack;
    // RuleTable releases on hot reload).
    static readonly RuleTable<SkillCatalog, ConcurrentDictionary<(int Effect, byte Level), IReadOnlyDictionary<uint, int>?>> MonsterNativeSkillStats = new();

    public static IReadOnlyDictionary<uint, int>? NativeMonsterSkillStats(SkillCatalog catalog, int effect, byte level) =>
        effect < 0 ? null : MonsterNativeSkillStats.GetValue(catalog, _ => new()).GetOrAdd((effect, level), key =>
            GolemData.TrySkill(catalog, key.Effect, key.Level, out var native) ? native.Stats : null);

    static double NativeActionSeconds(MonsterModEffects mods, double swing, bool spell, IReadOnlyDictionary<uint, int>? stats) =>
        spell ? mods.CastSeconds(swing,
            NativeMonsterStat(stats, Stat.BaseCastSpeedPlusPct) + NativeMonsterStat(stats, Stat.CastSpeedPlusPct),
            NativeMonsterStat(stats, Stat.ActiveSkillCastSpeedPlusPctFinal))
        : stats is null ? mods.AttackSeconds(swing, false)
        : mods.AttackSeconds(swing, NativeMonsterStat(stats, Stat.AttackSpeedPlusPct),
            NativeMonsterStat(stats, Stat.ActiveSkillAttackSpeedPlusPctFinal));

    public static int NativeMonsterStat(IReadOnlyDictionary<uint, int>? stats, uint key) =>
        stats is not null ? stats.GetValueOrDefault(key) : 0;

    static Func<uint, int> NativeMonsterStatReader(IReadOnlyDictionary<uint, int> stats) =>
        key => stats.GetValueOrDefault(key);

    static Action MonsterPresentationNotifier(AreaFrames frames, uint id) =>
        () => { foreach (var p in frames.Players()) MonsterDebuffsChanged(p, id); };

    /// <summary>The distance (cells) at which a monster first notices a player: its variety's MinAgroRange when that
    /// is a real notice distance (0 &lt; Min &lt;= the monster's AggroRange), else its AggroRange. Official captures: zombies
    /// with a MinAgroRange of 40 first move towards the player at 36.6-39.9 cells.</summary>
    public static int MonsterNoticeRange(SpawnedMonster m) =>
        m.Variety is { MinAgroRange: > 0 and var min } && min <= m.AggroRange ? min : m.AggroRange;

    const string ClawHitRecently = "hit_with_claw";

    static double PlayerNoticeRangeFactor(Player player, double now)
    {
        var stats = PlayerStatValues(player);
        long stealth = stats.GetValueOrDefault(Stat.StealthPlusPct);
        int clawStealth = stats.GetValueOrDefault(Stat.StealthPlusPctIfHaveHitWithClawRecently);
        if (clawStealth != 0 && player.RecentEvents.Happened(ClawHitRecently, now)) stealth += clawStealth;
        return 100d / (100 + Math.Max(0L, stealth));
    }

    /// <summary>The player distance (cells) past which a chasing monster lets go: its AggroRange (MaxAgroRange) when
    /// its variety has a real notice distance, else twice its AggroRange. Official captures: no chase is re-issued past
    /// MaxAgroRange (106-108 cells).</summary>
    public static int MonsterLeashRange(SpawnedMonster m) =>
        m.Variety is { MinAgroRange: > 0 and var min } && min <= m.AggroRange ? m.AggroRange : 2 * m.AggroRange;

    /// <summary>Ranged spell engagement reach in cells: scales a 60-cell base by native
    /// <c>spell_maximum_action_distance_+%</c> and caps unmodified spells to on-screen range (40 cells for projectiles
    /// like bow monsters, 28 cells for non-projectile area spells like BatScreech), instead of firing across the full
    /// 105–135 cell MaxAgroRange. The Maven and Nucleus keep their arena-wide aggro reach.</summary>
    public static double MonsterSpellReach(SkillCatalog catalog, MonsterCatalog.Variety variety, int effect, int actionDistancePct)
    {
        double maxReach = Math.Max(variety.AttackRange, variety.AggroRange);
        if (MavenNucleus.Is(variety.Id)) return maxReach;
        double scaled = 60.0 * Math.Max(0.2, 1 + actionDistancePct / 100.0);
        if (actionDistancePct <= 0) scaled = Math.Min(scaled, catalog.IsProjectile(effect) ? 40.0 : 28.0);
        return Math.Clamp(scaled, variety.AttackRange, maxReach);
    }

    /// <summary>Base damage for an ordinary monster's spell from its level-scaled GrantedEffectStatSets
    /// (<c>spell_minimum/maximum_base_*_damage</c>, preserving elemental/chaos types so player resistances apply);
    /// falls back to the variety's physical base damage when the effect carries no spell base damage.</summary>
    public static DamagePacket MonsterSpellBaseDamage(IReadOnlyDictionary<uint, int>? nativeStats, int fallbackMin, int fallbackMax,
        double mapBossDamage = 1.0)
    {
        if (nativeStats is not null)
        {
            var damage = DamagePacket.Empty;
            foreach (var type in DamageTypes.ConversionOrder)
            {
                string slug = type.ToString().ToLowerInvariant();
                int min = NativeMonsterStat(nativeStats, Stat.Of($"spell_minimum_base_{slug}_damage"));
                int max = NativeMonsterStat(nativeStats, Stat.Of($"spell_maximum_base_{slug}_damage"));
                if (max > 0) damage = damage.Add(type, new(min, Math.Max(min, max)));
            }
            if (!damage.IsZero)
            {
                int more = NativeMonsterStat(nativeStats, Stat.ActiveSkillDamagePlusPctFinal);
                double factor = Math.Max(0, 1 + more / 100.0) * mapBossDamage;
                return factor == 1.0 ? damage : damage.Scale(factor);
            }
        }
        return DamagePacket.Of(DamageType.Physical, fallbackMin, fallbackMax);
    }

    // A monster's combat granted effect (MavenNucleus.CombatEffect: skip teleports/daemons). Weapon-polymorphic Melee
    // still counts as ranged when the variety's art is a bow or wand.
    public static bool MonsterAttackIsRanged(SkillCatalog skills, MonsterCatalog.Variety variety, int effect) =>
        MavenNucleus.AttackIsRanged(skills, effect) || variety.RangedWeapon && skills.IsAttack(effect);

    // A projectile skill's own stats go to the client with the attack's numbers: the client derives none itself
    // (11-skills.md §4), and without them a Sand Spitter's action faces its target like a melee swing instead of turning
    // its back to spit (`action_should_face_away_from_target`, with `projectile_uses_contact_position`, the spread and
    // minimum range from the stat set). The attack's numbers win on a shared key; the effect's cast-time and mana-cost
    // entries, which an attack action does not use, stay out.
    public static readonly uint[] MonsterSkillStatsNotSent =
        [Stat.BaseSpellCastTimeMs, Stat.VirtualBaseSpellCastTimeMs, Stat.HundredTimesCastsPerSecond, Stat.BaseManaCost, Stat.ManaCost];

    // A monster record's skill_behaviour_variation: its effect's SkillID, as the client's own skill-stat builder adds it
    // (SkillCatalog.BehaviourVariation), unless the record already says. Projectile records keep their own rule above
    // (MonsterProjectileSkillStats: a mortar's spell forms are sent without it, the server keeping their objects).
    public static IReadOnlyList<(uint, int)> WithBehaviourVariation(Player player, int effect, IReadOnlyList<(uint, int)> stats) =>
        SkillsFor(player).BehaviourVariation(effect) is int variation and > 0 && stats.All(s => s.Item1 != Stat.SkillBehaviourVariation)
            ? [.. stats, (Stat.SkillBehaviourVariation, variation)]
            : stats;

    // GeometryAttack +0x45 enables the final radius stat (0x1591) in 14196dde0.
    internal static int GeometryRadiusPercent(MonsterModEffects effects) =>
        (int)Math.Floor(100 * effects.AreaScaleFactor) - 100;

    internal static int MonsterRadiusPercent(SkillCatalog catalog, int effect, int level, MonsterModEffects? effects)
    {
        int final = effect is MonsterPulse.Viper or ArchitectBloodExplosion
            or MonsterCandidateCues.OakRain or MonsterCandidateCues.AliraRain or MonsterCandidateCues.GreustRain
            ? GolemData.Skill(catalog, effect, level).Stats.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal)
            : 0;
        return (100 + GeometryRadiusPercent(effects ?? MonsterModEffects.None)) * (100 + final) / 100 - 100;
    }

    internal const int ArchitectBloodExplosion = 9587;

    // 1412dcb60 and 141b04850 truncate only after scaling the full 30-cell radius.
    internal static int BloodExplosionRadius(SkillCatalog catalog, int level, MonsterModEffects? effects) =>
        30 * (100 + MonsterRadiusPercent(catalog, ArchitectBloodExplosion, level, effects)) / 100;

    // Native projectile actions read final counts from the actor record. The raw base/additional stats alone do
    // not emit a shot. Keep simulated mortars on their own publication path.
    public static IReadOnlyList<(uint, int)> MonsterActionSkillStats(Player player, int effect, int level, MonsterAttack attack,
        MonsterModEffects? effects = null)
    {
        var stats = ActionSkillStats(player, effect, level, attack, effects);
        // A storm's action (the monster FireStorm action, vtable 0x1433bfc50, slot 0x538 0x141d34510) runs its falls for
        // skill_effect_duration, not base_skill_effect_duration: without it the client dropped one fireball and ended
        // the storm (Frida, Fire Fury 2026-12-03), so the storm was invisible while the server's 30 falls hit.
        if (attack.Storm is { DurationMs: > 0 } storm && stats.All(s => s.Item1 != Stat.SkillEffectDuration))
            stats = [.. stats, (Stat.SkillEffectDuration, storm.DurationMs)];
        if (effect is MonsterCandidateCues.SewerNova or MonsterCandidateCues.SentinelFireNova or MonsterCandidateCues.SentinelColdNova or LightningTrigger
            && NativeMonsterSkillStats(SkillsFor(player), effect, (byte)level) is { } native)
        {
            if (stats.All(s => s.Item1 != Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal))
                stats = [.. stats, (Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal, SkillArea.RadiusPercent(native.GetValueOrDefault, spell: true))];
            if (effect == LightningTrigger && stats.All(s => s.Item1 != Stat.SkillEffectDuration))
                stats = [.. stats, (Stat.SkillEffectDuration, native.GetValueOrDefault(Stat.BaseSkillEffectDuration))];
        }
        if (MonsterBlastRain(effect) && NativeMonsterSkillStats(SkillsFor(player), effect, (byte)level) is { } rain)
        {
            var (speed, radius) = MonsterRainStats(rain, effects ?? MonsterModEffects.None);
            stats = [.. stats, (Stat.ArrowRainFallSpeedPlusPct, speed), (Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal, radius)];
        }
        // The client sizes a Bladefall's volley rectangle by this stat (0x14193efd0).
        if ((MonsterCombos.GuardConeArrow(effect) || ArchitectStomps.IsStomp(effect) || MonsterPulse.Applies(effect)
            || effect is ArchitectBloodExplosion
                or MonsterCandidateCues.OakRain or MonsterCandidateCues.AliraRain or MonsterCandidateCues.GreustRain
                || IsMonsterBladefall(effect))
            && MonsterRadiusPercent(SkillsFor(player), effect, level, effects) is int percent and not 0)
            stats = [.. stats, (Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal, percent)];
        if (!attack.Proxy) return stats;
        // Explicitly zero totem placement flags on proxy skills (as SpellTotems.TotemProxy does): omitting them leaves
        // GrantedEffectStatSets.ImplicitStats intact on the client, which tries to play LayTrap on the totem body.
        var totem = TotemFlags.ToHashSet();
        return [.. stats.Where(s => !totem.Contains(s.Item1)
                && s.Item1 is not (Stat.SkillIsNonPathing or Stat.UsesNoMana or Stat.ManaCost)),
            .. TotemFlags.Select(static flag => (flag, 0)),
            (Stat.SkillIsNonPathing, 1), (Stat.UsesNoMana, 1), (Stat.ManaCost, 0)];
    }

    /// <summary>The flags that make a skill a totem's summon (SpellTotems.TotemProxy clears the same).</summary>
    static readonly uint[] TotemFlags = [Stat.IsTotem, Stat.BaseSkillIsTotemified, Stat.SkillIsTotemified];

    static IReadOnlyList<(uint, int)> ActionSkillStats(Player player, int effect, int level, MonsterAttack attack,
        MonsterModEffects? effects = null)
    {
        var catalog = SkillsFor(player);
        IReadOnlyList<(uint, int)> Art(IReadOnlyList<(uint, int)> stats) =>
            catalog.ArtVariation(effect) is int art and > 0 && Stat.SkillArtVariation is var key
                && stats.All(s => s.Item1 != key) ? [.. stats, (key, art)] : stats;
        // Maligaro's cascade is cast as a spell (RottingCoreSoulsEncounter passes forceSpell), so its record needs the
        // cast time too: the client scales the clip to virtual_base_spell_cast_time_ms (0x1419ea070), and a clip of
        // length 0 mostly skips the contact event that starts the cascade.
        if (effect == RottingCoreSoulsEncounter.MaligaroCascade)
            attack = attack with { Spell = true, Seconds = catalog.CastTimeMs(effect) / 1000d };
        if (effect == TempleScholarIncinerate)
            return Art(WithBehaviourVariation(player, effect, (attack with { Seconds = attack.Seconds / TempleIncinerateStageCount }).SkillStats()));
        if (attack.Projectile is not null) return Art(MonsterProjectileSkillStats(player, effect, level, attack));
        var own = Art(WithBehaviourVariation(player, effect, attack.SkillStats()));
        if (effect == MonsterSkills.MercenaryCyclone)
        {
            var stats = GolemData.Skill(catalog, effect, level).Stats;
            return [.. own, (Stat.CycloneMovementSpeedPlusPctFinal, stats.GetValueOrDefault(Stat.CycloneMovementSpeedPlusPctFinal)),
                (Stat.EnemyKnockbackDirectionIsReversed, stats.GetValueOrDefault(Stat.EnemyKnockbackDirectionIsReversed))];
        }
        if (effect == MercenaryFlameblastEffect)
        {
            var stats = NativeMonsterSkillStats(catalog, effect, (byte)level);
            return [.. own, (Stat.FlameblastMaximumStages, NativeMonsterStat(stats, Stat.FlameblastMaximumStages)),
                (Stat.VaalFlameblastRadiusPlusPerStage, NativeMonsterStat(stats, Stat.VaalFlameblastRadiusPlusPerStage))];
        }
        if (effect == MercenaryStaticStrikeEffect)
        {
            var stats = GolemData.Skill(catalog, effect, level).Stats;
            return [.. own, (Stat.StaticStrikeBaseZapFrequencyMs, stats.GetValueOrDefault(Stat.StaticStrikeBaseZapFrequencyMs)),
                (Stat.StaticStrikeNumberOfBeamTargets, stats.GetValueOrDefault(Stat.StaticStrikeNumberOfBeamTargets)),
                (Stat.NumberOfChains, stats.GetValueOrDefault(Stat.NumberOfChains))];
        }
        if (effect == MercenaryShockNovaEffect)
        {
            var stats = GolemData.Skill(catalog, effect, level).Stats;
            return [.. own, (Stat.SpellRepeatCount, SpellRepeats(player, effect, stats.GetValueOrDefault)),
                (Stat.SupportGreaterSpellEchoAreaOfEffectPlusPctPerRepeat,
                    stats.GetValueOrDefault(Stat.SupportGreaterSpellEchoAreaOfEffectPlusPctPerRepeat))];
        }
        if (effect == BoarBanditReaveEffect && BoarReaveRepeats(catalog, level) is > 0 and var repeats)
            return [.. own, (Stat.AttackRepeatCount, repeats)];
        if (IsHostilePerforate(effect))
        {
            int spears = NativeMonsterStat(NativeMonsterSkillStats(catalog, effect, (byte)level), Stat.BloodSpearsBaseNumberOfSpears);
            return [.. own, (Stat.VirtualBloodSpearsTotalNumberOfSpears, spears)];
        }
        if (catalog.EffectId(effect) is { } suicideId
            && (IsSuicideExplosionEffect(suicideId) || suicideId == ConsumePhantasmEffect))
            return EssenceInsectSkillStats(player, attack, own, effects, suicideId);
        // Monster ChargedBlast (0x20af) has empty client visual hooks (+0x4f0/+0x4f8 at 0x14344dab0) and would
        // multiply attack.Seconds by (1 + skill_repeat_count) if raw repeats were forwarded, locking client walk.
        if (attack.Summon is null && attack.Trap is null && catalog.ActionHash(effect) == ChargedBlastAction)
            return [.. own, (Stat.SkillRepeatCount, 0)];
        var raw = catalog.EffectStats(effect, level);
        // The client runs a trigger cascade from the skill record alone: without the cascade's stats it reads every
        // cascade stat as 0 and places no spike.
        // The effect number is enough: the only records holding one are those whose spikes the server builds (the
        // archers' combo and the Rotting Core's bind of Maligaro's soul). A generic kit leaves a bare cascade out, so
        // KraitynArcher and the other Maligaro varieties that list 8429 / 8481 never send it.
        if (MonsterCandidateCues.IsArcherCascade(effect) || effect == RottingCoreSoulsEncounter.MaligaroCascade)
        {
            var sent = own.Select(s => s.Item1).Concat(MonsterSkillStatsNotSent).ToHashSet();
            return [.. raw.Where(s => !sent.Contains(s.Item1)), .. own];
        }
        // The client receives final stats without running the Nova targeting calculator.
        if (attack.Spell && !attack.AreaAtSelf && catalog.IsNova(effect)
            && raw.Any(s => s.Item1 == Stat.NovaSpellsCastAtTargetLocation && s.Item2 != 0))
            own = [.. own, (Stat.VirtualSelfTargetedSkillsTargetLocationInstead, 1)];
        bool groundWave = effect is MercenarySunderEffect or MercenarySnakingFissureEffect;
        if (MonsterCombos.GuardConeArrow(effect) || !attack.Ranged && attack.Trap is null && !groundWave)
            // The client plays the spell again for each repeat, as the server lands it (AreaSpellRepeats).
            return LandsOncePerCast(attack) && BossMoves.AreaRepeats(catalog, effect, key => raw.FirstOrDefault(s => s.Item1 == key).Item2)
                is > 0 and var casts ? [.. own, (Stat.SkillRepeatCount, casts)] : own;
        if (attack.Trap is null && !groundWave)
        {
            int Get(uint key) => raw.FirstOrDefault(s => s.Item1 == key).Item2;
            int count = Get(Stat.NumberOfProjectilesOverride) is > 0 and var fixedCount ? fixedCount
                : Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) + Get(Stat.NumberOfAdditionalProjectiles)
                    + Get(Stat.NumberOfAdditionalArrows) + (effects?.AdditionalProjectiles ?? 0);
            count = Math.Max(1, count);
            own = [.. own, (Stat.TotalNumberOfProjectilesToFire, count), (Stat.VirtualTotalNumberOfProjectiles, count),
                (Stat.TotalNumberOfArrowsToFire, count), (Stat.VirtualTotalNumberOfArrows, count)];
        }
        var taken = own.Select(s => s.Item1).ToHashSet();
        foreach (uint key in MonsterSkillStatsNotSent) taken.Add(key);
        return [.. raw.Where(s => !taken.Contains(s.Item1)), .. own];
    }

    public static IReadOnlyList<(uint, int)> MonsterProjectileSkillStats(Player player, int effect, int level, MonsterAttack attack)
    {
        var own = attack.InPlaceSkillStats();
        // A mortar attack is the client's own: its action fires only with a count on the record and draws the MonsterMortar
        // row skill_behaviour_variation names (StatKeys). GGG's base Spitter records carry row 183 and the three counts at
        // its skill's 1, on lockstep and predictive, and its server creates no projectile object; the Gateway's then sends
        // none (MonsterProjectileProfile). The count is the skill's (SkillCatalog.MonsterProjectile), so the client draws as
        // many as the server lands.
        if (attack.Projectile is { Variation: > 0 } mortar)
            own = [.. own, (Stat.SkillBehaviourVariation, mortar.Variation), (Stat.TotalNumberOfProjectilesToFire, mortar.Count),
                (Stat.VirtualTotalNumberOfProjectiles, mortar.Count), (Stat.VirtualTotalNumberOfArrows, mortar.Count)];
        // A spell-form mortar's action draws its shot too, from the same stat (row 0, MortarMolten, without it).
        else if (attack.Projectile is { SpellMortarRow: > 0 } spellMortar)
            own = [.. own, (Stat.SkillBehaviourVariation, spellMortar.SpellMortarRow)];
        var taken = own.Select(s => s.Item1).ToHashSet();
        foreach (uint key in MonsterSkillStatsNotSent) taken.Add(key);
        return [.. SkillsFor(player).EffectStats(effect, level).Where(s => !taken.Contains(s.Item1)), .. own];
    }

    /// <summary>The sequence of a monster's actions (0x1ab); the client's clip selector is seeded with it.</summary>
    public const ushort MonsterActionSequence = 0xffff;

    // Predictive only (a lockstep client's chase walk-up swings by its own goal test, StepFrames): how long after its order
    // a melee swing can still turn out not to have begun on the client, and how far inside its reach a monster must be to
    // swing at a walking player (37 cells a second over the order's way to the client). Neither is sourced yet.
    const double SwingOrderSeconds = .15, MovingReachMargin = 2;
    // A melee walk-up farther than this past the reach goes in legs of this many cells (07 §5): the client paths every
    // order out of one budget per frame, which a search toward a player a long way off spends, finding nothing 27–57 %
    // of the time, and one of a dozen cells leaves whole, finding its path 94 % (live 2026-11-03).
    const int LegCells = 12;

    // A projectile skill's release, from what the client itself plays: the clip of the variety's ACT pool for the skill's
    // animation key (MonsterMortar.Animation; the Spitter's SpellProjectile = attack1, attack2), chosen with the native
    // sequence-seeded selector, gives the contact keyframe's time, which the client stretches to the attack time, and its
    // position. The skill's stats say whether the shot leaves from that position (projectile_uses_contact_position),
    // whether the offset follows the model's scale (use_scaled_contact_offset, MonsterVarieties ModelSizeMultiplier) and
    // whether the monster turns its back for it (action_should_face_away_from_target). Without rig data: null, the
    // halfway release and the default point.
    public static MonsterRelease? MonsterReleaseFor(Player player, MonsterCatalog.Variety variety, int effect, int level,
        SkillCatalog.MonsterProjectileInfo projectile, ushort sequence = MonsterActionSequence) =>
        MonsterReleaseFor(player, variety, effect, level, projectile, sequence, animationOverridden: false);

    internal static MonsterRelease? MonsterReleaseFor(Player player, MonsterCatalog.Variety variety, int effect, int level,
        SkillCatalog.MonsterProjectileInfo projectile, ushort sequence, bool animationOverridden)
    {
        if (!animationOverridden && MonsterNativeCombatCues.BoulderRelease(variety, effect) is { } boulder) return boulder;
        if (!animationOverridden && MonsterNativeCombatCues.PurifierRelease(variety, effect) is { } holySpray) return holySpray;
        var catalog = SkillsFor(player);
        var stats = catalog.EffectStats(effect, level);
        bool Has(uint name) => name is var key && stats.Any(s => s.Item1 == key && s.Item2 != 0);
        // A weapon-stanced monster (a Rogue Exile) plays its stance's clip for the skill's own row: Igna Phoenix's
        // Fireball is the Staff stance's SpellProjectileFire, not a root pool. The stance clips carry no position.
        if (SkillAnimations.IsStanced(variety.Id)
            && (animationOverridden ? projectile.AnimationKey : SkillAnimations.Key(catalog, effect, DualWields(variety))) is { } key
            && SkillAnimations.StanceClip(variety.Id, SkillAnimations.StanceName(variety.Weapons), key, sequence) is { ContactFraction: double at } stanced)
            return new(stanced.Animation, at, null, Has(Stat.ActionShouldFaceAwayFromTarget));
        var clip = (!animationOverridden && projectile.Variation == 0 ? MonsterCandidateCues.For(catalog, variety, effect, sequence)?.Clip : null)
            ?? catalog.MonsterContact(variety.Id, projectile.AnimationKey ?? "Melee", sequence, projectile.FallbackAnimationKey);
        if (clip is null) return null;
        var point = Has(Stat.ProjectileUsesContactPosition) ? clip.Point : null;
        if (point is { } p && Has(Stat.UseScaledContactOffset)) point = p.Scaled(variety.ModelScale);
        return new(clip.Animation, clip.ContactFraction ?? 0.5, point, Has(Stat.ActionShouldFaceAwayFromTarget));
    }

    /// <summary>When a weapon-stanced monster's (a Rogue Exile's) kit skill lands, as a fraction of its action: the contact
    /// of the clip its stance plays for the skill's Animation row (SkillAnimations; Leap Slam's hit_ground), chosen with the
    /// action's sequence as the client chooses it. <paramref name="key"/> names the row instead (a walk-up swing's
    /// Melee). Null for any other monster, or without a pool for the row.</summary>
    public static double? StanceContact(Player player, SpawnedMonster m, MonsterAttack a, ushort sequence, string? key = null) =>
        StanceClipOf(player, m, a, sequence, key)?.ContactFraction;

    /// <summary>The clip a stanced monster plays for the attack (StanceContact); null for one with no stances.</summary>
    public static SkillCatalog.MonsterClipContact? StanceClipOf(Player player, SpawnedMonster m, MonsterAttack a, ushort sequence,
        string? key = null)
    {
        if (m.Variety is not { } variety || !SkillAnimations.IsStanced(variety.Id)) return null;
        key ??= !string.IsNullOrEmpty(a.AnimationKey) ? a.AnimationKey
            : a.Effect is int effect ? SkillAnimations.Key(SkillsFor(player), effect, DualWields(variety)) : null;
        return key is null ? null : SkillAnimations.StanceClip(variety.Id, SkillAnimations.StanceName(variety.Weapons), key, sequence);
    }

    /// <summary>It holds a weapon in each hand: its off hand is no shield (ItemStances 10) or quiver (9).</summary>
    // A second weapon in the off hand: not a shield or a quiver (stances 9, 10), nor an entry that is no weapon (stance 0xff:
    // a bow, which is held in that hand, MonsterCatalog's bow records).
    public static bool DualWields(MonsterCatalog.Variety variety) => variety.Weapons.Any(w => w.Slot == 1 && w.Stance is not (9 or 10 or 0xff));

    // Off-hand attack slot on a monster variety: includes dual-wielded weapons and off-hand items whose ItemClass has no
    // stance (e.g. Cannibal ThrowFire's torch, ItemClasses 36 Unarmed: Stance 0xff, Type 37 != 0x68 NoWeaponType). Client
    // off-hand/mortar actions (FUN_141b71790) read OffHandTotalBaseWeaponAttackDurationMs (0x221b); when 0, the animation
    // runs at speed 0.0 and permanently freezes the monster on its first throw while subsequent 0x1ab orders queue forever.
    public static bool HasOffHandWeapon(MonsterCatalog.Variety variety) =>
        variety.Weapons.Any(w => w.Slot == 1 && w.Stance is not (9 or 10) && w.Type != 0x68);

    const int VaalGargantuanWildStrike = 5175;
    const int VaalFallenElementalHit = 296;
    internal const int LitaniusCurseNova = 5997;

    // The native selector seeds the clip from this action (0x141e9fa80). Keep its contact and launch point together;
    // another action may start on the actor while this shot is in flight. Scripted releases retain their own recipe.
    public static MonsterAttack MonsterAttackForSequence(Player player, SpawnedMonster monster, MonsterAttack attack, ushort sequence)
    {
        if (attack.Effect is VaalGargantuanWildStrike or MercenaryWildStrikeEffect && attack.WildStrikeElement is null)
        {
            int percent = NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player), attack.Effect!.Value, monster.Level),
                Stat.ElementalStrikePhysicalDamagePctToConvert);
            if (percent > 0)
            {
                var element = SelectMonsterAttackElement(player, ref monster.LastWildStrikeElement);
                attack = attack with
                {
                    Damage = MonsterModEffects.ConvertHit(attack.Damage,
                        new DamageConversion().AddSkill(DamageType.Physical, element, percent)),
                    WildStrikeElement = element,
                };
            }
        }
        else if (attack.Effect == VaalFallenElementalHit)
        {
            var element = SelectMonsterAttackElement(player, ref monster.LastElementalHitElement);
            if (monster.ObjectId != 0)
            {
                uint index = (uint)((int)DamageType.Fire - (int)element);
                player.Area.Buffs.Set(monster.ObjectId, new(ElementalHitMemoryBuff, monster.ObjectId, sequence, List: [index]));
            }
            // This effect supplies a weapon multiplier, with no separate elemental base ranges.
            // Deliver the scaled weapon basis as the selected element, keeping only matching added damage.
            attack = attack with
            {
                Damage = OnlyType(attack.Damage, element)
                    .Add(element, attack.Damage[DamageType.Physical], physicalOrigin: true),
                OnlyDamageType = element,
            };
        }
        else if (attack.Effect == LitaniusCurseNova && attack.Projectile is { } nova)
        {
            double now = AreaTime(player);
            int removed = RemoveMonsterCursesForNova(player, monster, now);
            int perCurse = NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player), LitaniusCurseNova, monster.Level),
                Stat.CurseNovaDamagePlusPctFinalPerCurseRemoved);
            var element = (DamageType)((int)DamageType.Lightning + AreaRng(player).Next(3));
            var art = SkillsFor(player).Projectile("Metadata/Projectiles/CurseNova" + element);
            attack = attack with
            {
                Damage = OnlyType(attack.Damage, element)
                    .Add(element, attack.Damage[DamageType.Physical], physicalOrigin: true)
                    .Scale(1 + removed * perCurse / 100d),
                Projectile = art is { } shot ? nova with { Metadata = shot.Id, Speed = shot.Speed } : nova,
                OnlyDamageType = element,
            };
        }
        if (!string.IsNullOrEmpty(attack.AnimationKey) && monster.Variety is { } animVariety)
        {
            if (attack.Projectile is { } projectile)
            {
                var resolved = !string.Equals(projectile.AnimationKey, attack.AnimationKey, StringComparison.Ordinal)
                    ? projectile with { AnimationKey = attack.AnimationKey } : projectile;
                attack = attack with
                {
                    Release = MonsterReleaseFor(player, animVariety, attack.ReleaseEffect ?? attack.Effect ?? -1,
                        monster.Level, resolved, sequence, animationOverridden: true),
                };
            }
            else if (attack.Release is not null)
                attack = attack with { Release = null };
        }
        else if (attack is { ReleaseEffect: int effect, Projectile: { } projectile } && monster.Variety is { } variety)
        {
            attack = attack with { Release = MonsterReleaseFor(player, variety, effect, monster.Level, projectile, sequence) };
        }
        return attack;
    }

    // Unlike DamagePacket.Of, keeps the part of that type that came from physical damage.
    static DamagePacket OnlyType(DamagePacket hit, DamageType only) =>
        hit.Select((type, range) => type == only ? range : default);

    static DamageType SelectMonsterAttackElement(Player player, ref DamageType? previous)
    {
        Span<DamageType> elements = [DamageType.Lightning, DamageType.Cold, DamageType.Fire];
        int count = elements.Length;
        if (previous is { } last) elements[(int)last - (int)DamageType.Lightning] = elements[--count];
        var chosen = elements[AreaRng(player).Next(count)];
        previous = chosen;
        return chosen;
    }

    // Creates one monster: registers its type at this level (0x20, once per connection), creates it (0x2bb) and puts it in
    // the wake zone (0x1a9), and keeps it for the AI. /spawn_mob, the area's packs (PopulateArea) and the player's minions
    // (extra stats on its Stats component; owned runs under the lock that adds it) use it. Its object id.
    public enum MonsterPlacement { Proposed, Established }

    // Old saves can include states from an add-on that the direct type never read.
    // A mismatched count is fatal on create. Keep the current layout and carry over
    // only server overrides for names still present on this type.
    static StateMachineData? RestoredStates(StateMachineData? current, StateMachineData? saved)
    {
        if (current is null || saved is null) return current;
        if (current.SharedStates.Count == saved.SharedStates.Count && current.SharedTimers == saved.SharedTimers)
            return (saved.Names is null && current.Names is not null)
                || (saved.TimerNames is null && current.TimerNames is not null)
                ? saved with { Names = saved.Names ?? current.Names, TimerNames = saved.TimerNames ?? current.TimerNames }
                : saved;
        if (saved.Names is { } names)
            foreach (int index in saved.Overridden)
                if ((uint)index < (uint)names.Count && index < saved.SharedStates.Count)
                    current = current.Set(names[index], saved.SharedStates[index]);
        return current;
    }

    // SavedMonster's cell is established world state. The native Positioned reader (141e323f0) copies XY;
    // it does not run a nearest-clear search. This is shared by normal re-entry and population replay.
    // A planned one (SavedMonster.Planned) is created as the area's population creates its monsters: at a clear cell
    // by its planned one, with its mods rolled now. bulk: see SpawnMonster.
    public static async Task<uint> RestoreMonster(Player player, MonsterCatalog.Variety variety,
        SavedMonster saved, bool bulk = false)
    {
        bool mapAgony = saved.NoRewards && variety.Id == CreepingAgonyActor
            && MapModsOf(player)?.Get(Stat.MapContainsCreepingAgony) > 0;
        // Set at admission: a restored one that still waits buried (MonsterEmerge) never reaches owned.
        Action<uint, SpawnedMonster>? marks =
            saved.NoRewards || saved.ExcludedFromRemaining || saved.RestoreAtEntry ? (_, m) =>
        {
            m.NoRewards |= saved.NoRewards;
            m.ExcludedFromRemaining |= saved.ExcludedFromRemaining;
            m.RestoreAtEntry = saved.RestoreAtEntry;
        } : null;
        var instance = player.Instance;
        var area = player.Area;
        var (kit, mark, link) = await MapEssences.Restored(player, variety, saved);
        if (!ReferenceEquals(player.Instance, instance) || !ReferenceEquals(player.Area, area)) return 0;
        uint admitted = 0;
        Action<uint, SpawnedMonster>? admission = marks is null && mark is null ? null
            : (id, m) => { marks?.Invoke(id, m); mark?.Invoke(m); admitted = id; };
        uint monster;
        try
        {
            monster = await (saved.Planned
                ? SpawnPackMonster(saved.PackId, player, variety, saved.Level, saved.Rarity, saved.X, saved.Y,
                    log: false, mods: saved.Mods.Mods.Count == 0 ? null : saved.Mods, alone: false, bulk: bulk,
                    extraMods: saved.Mods.Mods.Count == 0 && saved.Mods.Effects.Ids.Count > 0 ? saved.Mods : null,
                    dropsAreaCard: saved.DropsAreaCard, planned: true)
                : WasItemisedCorpse(saved) ? PlaceItemisedCorpse(player, variety, (saved.X, saved.Y),
                    saved.Level, saved.Mods)
                : SpawnPackMonsterRestoring(saved.PackId, player, variety, saved.Level, saved.Rarity, saved.X, saved.Y,
                    friendly: !saved.Hostile, log: false, damagedLife: saved.Life, mods: saved.Mods,
                    unrisen: saved.Unrisen, rotation: saved.Rotation,
                        placement: MonsterPlacement.Established, bulk: bulk,
                    savedConversion: saved.LifeConvertedToShield,
                    scripted: saved.Scripted, ownedLooks: saved.Equipped, dropsAreaCard: saved.DropsAreaCard,
                    nonBlocking: mapAgony || IsValdoRuinGhost(saved.Variety),
                    owned: mapAgony || IsValdoRuinGhost(saved.Variety) || marks is not null ? (_, m) =>
                    {
                        if (mapAgony) PrepareCreepingAgonyActor(_, m);
                        if (IsValdoRuinGhost(saved.Variety)) PrepareValdoRuinGhost(_, m);
                    } : null,
                    onAdmission: admission,
                    shape: o => o with
                    {
                        StateMachine = RestoredStates(o.StateMachine, saved.States),
                            CurrentAction = saved.CurrentAction,
                        MercenaryBuild = saved.ActorBuild, TerrainBlocked = saved.TerrainBlocked,
                    },
                    ownedKit: saved.OwnedSkillEffects is { Length: > 0 } effects
                        ? OwnedKit(player, variety, saved.Level, effects, saved.Mods.Effects) : null,
                    extraKit: kit));
        }
        finally
        {
            // The link takes the area gate, so it runs after the create's send locks. A send that throws after
            // admission leaves the monster in the area.
            if (link is not null && admitted != 0) await link(admitted);
        }
        return monster;
    }

    // A saved own kit, rebuilt in its saved order: each entry keeps the actor skill id the client was told
    // (0x4000 + its place in the kit), including continuation-only ones (saved as ~effect) between chosen ones.
    // The kit comes from the module that built it (MonsterKitHooks.OwnedKit), so its own shaping survives; any entry,
    // continuations included, matches by effect. Without one it is rebuilt from the bare effects, and an entry the
    // rebuilt kit lacks, and every continuation, is the effect's plain attack.
    static IReadOnlyList<MonsterKitSkill> OwnedKit(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyList<int> effects, MonsterModEffects? modifiers = null)
    {
        var owned = MonsterKitHooks.HasOwnedKitProviders ? MonsterKitHooks.OwnedKit(player, variety, level, effects) : null;
        List<MonsterKitSkill> rebuilt = owned is not null ? [.. owned]
            : [.. modifiers is { Ids.Count: > 0 }
                ? BossKits.KitFromEffects(player, variety, level, [.. effects.Where(e => e >= 0)], modifiers)
                : BossKits.KitFromEffects(player, variety, level, [.. effects.Where(e => e >= 0)])];
        var all = new MonsterKitSkill[effects.Count];
        for (int i = 0; i < effects.Count; i++)
        {
            bool continuation = effects[i] < 0;
            int effect = continuation ? ~effects[i] : effects[i];
            ushort id = (ushort)(0x4000 + i);
            int at = owned is not null ? rebuilt.FindIndex(k => k.Effect == effect)
                : continuation ? -1 : rebuilt.FindIndex(k => k.Effect == effect && !k.ContinuationOnly);
            MonsterKitSkill skill;
            if (at >= 0) { skill = rebuilt[at]; rebuilt.RemoveAt(at); }
            else
            {
                var raw = BossKits.AttackFor(player, variety, level, effect, id) with { Effect = effect };
                var attack = modifiers is { Ids.Count: > 0 }
                    ? BossKits.ScaleOwnedKit([new MonsterKitSkill(effect, raw, 0)], modifiers, level)[0].Attack
                    : BossKits.ApplyNativeConversion(raw, level);
                skill = new(effect, attack, 0);
            }
            all[i] = skill with { Attack = skill.Attack with { SkillId = id }, ContinuationOnly = continuation };
        }
        return all;
    }

    // An area's monsters are all placed at its first entry (14-monster-packs.md §2). One placed far from the player is
    // held back (InstanceWorld.HeldBackMonsters): it is the instance's, counted and saved with it, but it is not
    // created yet, so it is on no client and nothing acts on it or sends about it. RevealHeldBack creates it when a
    // player comes near: up to PopulationRevealPerPass nearest per pass within PopulationRevealCells (a screen is about
    // 50 cells across), and up to PopulationShownPerPass from the outer ring out to PopulationShowCells, the wake
    // zone's half-side, so walking into dense packs or teleporting into a full region never stalls a
    // frame and none is created only to be put to sleep.
    public const int PopulationRevealCells = 120;
    public const int PopulationShowCells = RelevanceTileRadius * TileSize;
    public const int PopulationRevealPerPass = 6;
    public const int PopulationShownPerPass = 6;

    // A unique, a monster with a boss bar, or a campaign boss is never held back: fights and quest scripts address it
    // wherever the player stands, and StepAreaWake wakes a far boss when a player enters its 15×15-tile wake zone.
    static bool HeldBackAt(MonsterCatalog.Variety variety, MonsterRarity rarity, bool hostile, (int X, int Y) at, (int X, int Y) player) =>
        hostile && rarity != MonsterRarity.Unique && !variety.BossHealthBar && !BossKits.IsCampaignBoss(variety)
        && Dist(at, player) > PopulationRevealCells;

    /// <summary>The monsters the area still holds back: all hostile and alive. In the area's frame.</summary>
    public static IReadOnlyList<SavedMonster> HeldBackLocked(Player player) =>
        (IReadOnlyList<SavedMonster>?)player.Instance?.World.HeldBackMonsters ?? [];

    /// <summary>Creates the held-back monsters a player of the instance has come near: up to 6/frame prioritizing the
    /// 15×15-tile wake zone (created awake) and then the outer 21×21-tile relevance ring (created asleep, waking cleanly
    /// via StepAreaWake when approached).</summary>
    static List<SavedMonster>? CollectHeldBackReveals(Player player, List<SavedMonster> held)
    {
        double now = AreaTime(player);
        var snapshot = player.Instance.PlayersSnapshot;
        Span<(int X, int Y)> playerPos = snapshot.Length <= 16
            ? stackalloc (int X, int Y)[snapshot.Length]
            : new (int X, int Y)[snapshot.Length];
        int playerCount = 0;
        for (int i = 0; i < snapshot.Length; i++)
        {
            var c = snapshot[i];
            if (!c.Closed && !c.LeavingArea && c.Connection.PlayerSent && InGame.ContainsKey(c))
                playerPos[playerCount++] = c.Walk.Position(now);
        }
        if (playerCount == 0) return null;
        List<(SavedMonster Held, double Distance)>? near = null;
        List<(SavedMonster Held, double Distance)>? ring = null;
        for (int i = 0; i < held.Count; i++)
        {
            var h = held[i];
            int tileDist = int.MaxValue;
            double d = double.MaxValue;
            for (int p = 0; p < playerCount; p++)
            {
                var playerAt = playerPos[p];
                int td = TileDistance((h.X, h.Y), playerAt);
                if (td < tileDist) tileDist = td;
                double cd = Dist((h.X, h.Y), playerAt);
                if (cd < d) d = cd;
            }
            if (tileDist <= WakeZoneTileRadius) (near ??= []).Add((h, d));
            else if (tileDist <= RelevanceTileRadius) (ring ??= []).Add((h, d));
        }
        if (near is null && ring is null) return null;
        var due = new List<SavedMonster>(PopulationRevealPerPass);
        if (near is not null)
        {
            if (near.Count > 1) near.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
            int take = Math.Min(near.Count, PopulationRevealPerPass);
            for (int i = 0; i < take; i++) due.Add(near[i].Held);
        }
        int ringBudget = Math.Min(PopulationShownPerPass, PopulationRevealPerPass - due.Count);
        if (ringBudget > 0 && ring is not null)
        {
            if (ring.Count > 1) ring.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
            int take = Math.Min(ring.Count, ringBudget);
            for (int i = 0; i < take; i++) due.Add(ring[i].Held);
        }
        return due.Count == 0 ? null : due;
    }

    public static async Task RevealHeldBack(Player player)
    {
        var held = player.Instance.World.HeldBackMonsters;
        if (held.Count == 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || !player.Connection.PlayerSent) return;
        var due = CollectHeldBackReveals(player, held);
        if (due is null) return;
        // By identity: two planned monsters of one kind on one cell are equal records.
        var leaving = new HashSet<SavedMonster>(due, ReferenceEqualityComparer.Instance);
        held.RemoveAll(leaving.Contains);
        int created = 0;
        try
        {
            // They leave the list before they are among the monsters: the overlay's count waits for the last of them.
            using var recount = HoldMonstersRemaining(player);
            for (; created < due.Count; created++)
                if (Monsters.Find(due[created].Variety.ToString()) is { } variety
                    && await RestoreMonster(player, variety, due[created], bulk: true) == 0) break;
        }
        finally
        {
            // What was not created (this connection is going) stays the instance's: the next runner's pass creates it.
            if (created < due.Count) held.AddRange(due.Skip(created));
            player.Connection.Performance.Count("held-back reveal passes");
            player.Connection.Performance.Count("held-back monsters created", created);
        }
        // A kill counted while the count was held.
        await SendRemainingMonsters(player);
    }

    // Keep the signature used by mods built against 0.6.0-beta.
    public static Task<uint> SpawnMonster(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, string? name, bool friendly, bool log, uint? damagedLife,
        MonsterModSet? mods, bool alone, bool? unrisen, float rotation,
        IReadOnlyList<(uint Key, int Value)>? extraStats, Action<uint, SpawnedMonster>? owned, Func<bool>? ownedCurrent,
        IReadOnlyList<GrantedSkill>? ownedSkills, uint? ownedMaximumLife, uint ownedMaximumEnergyShield, uint ownedEnergyShield,
        MonsterModSet? extraMods, bool scripted, IReadOnlyList<VisibleItem>? ownedLooks, Func<bool>? ownedAdmission,
        bool ownedInitialDeath, MonsterPlacement placement, int? lifePercent, MonsterMovement? movement,
        (uint Parent, string Bone, byte Kind, byte Flags)? attachTo, bool instanceOwned, bool bulk, bool nonBlocking) =>
        SpawnMonster(player, variety, level, rarity, x, y, name, friendly, log, damagedLife, mods, alone, unrisen, rotation,
            extraStats, owned, ownedCurrent, ownedSkills, ownedMaximumLife, ownedMaximumEnergyShield, ownedEnergyShield,
            extraMods, scripted, ownedLooks, extraKit: null, ownedAdmission, ownedInitialDeath, placement, lifePercent,
            movement, attachTo, instanceOwned, bulk, nonBlocking);

    // Keep the signature used by mods built before shape, currentAction and noBodyUntilReleased.
    public static Task<uint> SpawnMonster(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, string? name, bool friendly, bool log, uint? damagedLife,
        MonsterModSet? mods, bool alone, bool? unrisen, float rotation,
        IReadOnlyList<(uint Key, int Value)>? extraStats, Action<uint, SpawnedMonster>? owned, Func<bool>? ownedCurrent,
        IReadOnlyList<GrantedSkill>? ownedSkills, uint? ownedMaximumLife, uint ownedMaximumEnergyShield, uint ownedEnergyShield,
        MonsterModSet? extraMods, bool scripted, IReadOnlyList<VisibleItem>? ownedLooks, IReadOnlyList<MonsterKitSkill>? extraKit,
        Func<bool>? ownedAdmission, bool ownedInitialDeath, MonsterPlacement placement, int? lifePercent, MonsterMovement? movement,
        (uint Parent, string Bone, byte Kind, byte Flags)? attachTo, bool instanceOwned, bool bulk, bool nonBlocking) =>
        SpawnMonster(player, variety, level, rarity, x, y, name, friendly, log, damagedLife, mods, alone, unrisen, rotation,
            extraStats, owned, ownedCurrent, ownedSkills, ownedMaximumLife, ownedMaximumEnergyShield, ownedEnergyShield,
            extraMods, scripted, ownedLooks, extraKit, ownedAdmission, ownedInitialDeath, placement, lifePercent,
            movement, attachTo, instanceOwned, bulk, nonBlocking, shape: null);

    // The area's type set is shared. Every existing viewer needs the registration before
    // an ordinary spawn or a restored summon publishes a create using that type.
    static async Task EnsureMonsterTypeSent(Player player, MonsterCatalog.Variety variety, byte level,
        Func<bool>? ownedCurrent = null)
    {
        bool registered;
        lock (player.Area.MonsterTypes) registered = player.Area.MonsterTypes.Contains((variety.Row, level));
        if (registered) return;
        string typeLog = $"0x0020 monster type {variety.Id}@{level} (row {variety.Row})";
        if (player.Area.Owned)
        {
            if (CurrentGameWork && !player.Closed && !player.LeavingArea
                && (ownedCurrent is null || ownedCurrent()))
                await RegisterMonsterType(player, (ushort)variety.Row, level, typeLog);
        }
        else
        {
            byte[]? typeBytes = null;
            await Send(player, [], typeLog, atGate: () =>
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea
                    || (ownedCurrent is not null && !ownedCurrent()))
                    return null;
                bool added;
                lock (player.Area.MonsterTypes) added = player.Area.MonsterTypes.Add((variety.Row, level));
                if (!added) return null;
                player.Connection.SentMonsterTypes.TryAdd(((ushort)variety.Row, level), 0);
                typeBytes = InstanceEntities.MonsterTypes([((ushort)variety.Row, level)], preload: 0);
                return typeBytes.ToArray();
            });
            if (typeBytes is not null)
                foreach (var peer in player.Frames.Players())
                    if (!ReferenceEquals(peer, player) && !peer.Closed && !peer.LeavingArea)
                    {
                        peer.Connection.SentMonsterTypes.TryAdd(((ushort)variety.Row, level), 0);
                        await Send(peer, typeBytes.ToArray(), typeLog);
                    }
        }
    }

    public static Task<uint> SpawnMonster(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, string? name = null, bool friendly = false, bool log = true, uint? damagedLife = null,
        MonsterModSet? mods = null, bool alone = true, bool? unrisen = null, float rotation = 0,
        IReadOnlyList<(uint Key, int Value)>? extraStats = null, Action<uint, SpawnedMonster>? owned = null, Func<bool>? ownedCurrent = null,
        IReadOnlyList<GrantedSkill>? ownedSkills = null,
        uint? ownedMaximumLife = null, uint ownedMaximumEnergyShield = 0,
        uint ownedEnergyShield = 0,
        MonsterModSet? extraMods = null, bool scripted = false, IReadOnlyList<VisibleItem>? ownedLooks = null, IReadOnlyList<MonsterKitSkill>? extraKit = null,
        Func<bool>? ownedAdmission = null, bool ownedInitialDeath = false,
        MonsterPlacement placement = MonsterPlacement.Proposed, int? lifePercent = null,
        MonsterMovement? movement = null, (uint Parent, string Bone, byte Kind, byte Flags)? attachTo = null, bool instanceOwned = false,
        // An area's population (PopulateArea) is created in bulk: its create carries the wake and its glow, and the
        // producer does not wait for the birth, which on a lockstep client is a frame per monster.
        bool bulk = false, bool nonBlocking = false,
        // The create's own shape where its variety's row does not say (a mercenary's team, states and build); it is what the
        // instance keeps for a later player too.
        Func<MonsterObject, MonsterObject>? shape = null,
        // The kit the monster plays instead of any other, its variety's default attack included (a mercenary's build skills).
        IReadOnlyList<MonsterKitSkill>? ownedKit = null) =>
        SpawnPackMonster(0, player, variety, level, rarity, x, y, name, friendly, log, damagedLife, mods, alone, unrisen,
            rotation, extraStats, owned, ownedCurrent, ownedSkills, ownedMaximumLife, ownedMaximumEnergyShield,
            ownedEnergyShield, extraMods, scripted, ownedLooks, extraKit, ownedAdmission, ownedInitialDeath, placement,
            lifePercent, movement, attachTo, instanceOwned, bulk, nonBlocking, shape, ownedKit: ownedKit);

    /// <summary>Spawns an actor whose Actor animation seed is its object id's low 16 bits (retail Mercenaries),
    /// keeping the existing overloads source- and binary-compatible.</summary>
    public static Task<uint> SpawnMonster(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, bool animationSeedFromId,
        string? name = null, bool friendly = false, bool log = true, uint? damagedLife = null,
        MonsterModSet? mods = null, bool alone = true, bool? unrisen = null, float rotation = 0,
        IReadOnlyList<(uint Key, int Value)>? extraStats = null, Action<uint, SpawnedMonster>? owned = null, Func<bool>? ownedCurrent = null,
        IReadOnlyList<GrantedSkill>? ownedSkills = null,
        uint? ownedMaximumLife = null, uint ownedMaximumEnergyShield = 0,
        uint ownedEnergyShield = 0,
        MonsterModSet? extraMods = null, bool scripted = false, IReadOnlyList<VisibleItem>? ownedLooks = null, IReadOnlyList<MonsterKitSkill>? extraKit = null,
        Func<bool>? ownedAdmission = null, bool ownedInitialDeath = false,
        MonsterPlacement placement = MonsterPlacement.Proposed, int? lifePercent = null,
        MonsterMovement? movement = null, (uint Parent, string Bone, byte Kind, byte Flags)? attachTo = null, bool instanceOwned = false,
        bool bulk = false, bool nonBlocking = false,
        Func<MonsterObject, MonsterObject>? shape = null,
        IReadOnlyList<MonsterKitSkill>? ownedKit = null,
        Func<uint, IReadOnlyList<(uint Key, byte Kind, uint Value)>>? ownedBaseData = null) =>
        SpawnPackMonster(0, player, variety, level, rarity, x, y, name, friendly, log, damagedLife, mods, alone, unrisen,
            rotation, extraStats, owned, ownedCurrent, ownedSkills, ownedMaximumLife, ownedMaximumEnergyShield,
            ownedEnergyShield, extraMods, scripted, ownedLooks, extraKit, ownedAdmission, ownedInitialDeath, placement,
            lifePercent, movement, attachTo, instanceOwned, bulk, nonBlocking, shape, ownedBaseData: ownedBaseData,
            ownedKit: ownedKit, animationSeedFromId: animationSeedFromId);

    // Keep the signature used by mods built before ownedKit.
    public static Task<uint> SpawnMonster(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, string? name, bool friendly, bool log, uint? damagedLife,
        MonsterModSet? mods, bool alone, bool? unrisen, float rotation,
        IReadOnlyList<(uint Key, int Value)>? extraStats, Action<uint, SpawnedMonster>? owned, Func<bool>? ownedCurrent,
        IReadOnlyList<GrantedSkill>? ownedSkills, uint? ownedMaximumLife, uint ownedMaximumEnergyShield, uint ownedEnergyShield,
        MonsterModSet? extraMods, bool scripted, IReadOnlyList<VisibleItem>? ownedLooks, IReadOnlyList<MonsterKitSkill>? extraKit,
        Func<bool>? ownedAdmission, bool ownedInitialDeath, MonsterPlacement placement, int? lifePercent, MonsterMovement? movement,
        (uint Parent, string Bone, byte Kind, byte Flags)? attachTo, bool instanceOwned, bool bulk, bool nonBlocking,
        Func<MonsterObject, MonsterObject>? shape) =>
        SpawnMonster(player, variety, level, rarity, x, y, name, friendly, log, damagedLife, mods, alone, unrisen, rotation,
            extraStats, owned, ownedCurrent, ownedSkills, ownedMaximumLife, ownedMaximumEnergyShield, ownedEnergyShield,
            extraMods, scripted, ownedLooks, extraKit, ownedAdmission, ownedInitialDeath, placement, lifePercent,
            movement, attachTo, instanceOwned, bulk, nonBlocking, shape, ownedKit: null);

    /// <summary>The same, using a pre-allocated entity ID when ruleset packets must announce the actor before its create.
    /// Separate overload so existing compiled-mod signatures stay binary-compatible.</summary>
    public static Task<uint> SpawnMonster(uint presetId, Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, string? name = null, bool friendly = false, bool log = true, uint? damagedLife = null,
        MonsterModSet? mods = null, bool alone = true, bool? unrisen = null, float rotation = 0,
        IReadOnlyList<(uint Key, int Value)>? extraStats = null, Action<uint, SpawnedMonster>? owned = null, Func<bool>? ownedCurrent = null,
        IReadOnlyList<GrantedSkill>? ownedSkills = null,
        uint? ownedMaximumLife = null, uint ownedMaximumEnergyShield = 0,
        uint ownedEnergyShield = 0,
        MonsterModSet? extraMods = null, bool scripted = false, IReadOnlyList<VisibleItem>? ownedLooks = null, IReadOnlyList<MonsterKitSkill>? extraKit = null,
        Func<bool>? ownedAdmission = null, bool ownedInitialDeath = false,
        MonsterPlacement placement = MonsterPlacement.Proposed, int? lifePercent = null,
        MonsterMovement? movement = null, (uint Parent, string Bone, byte Kind, byte Flags)? attachTo = null, bool instanceOwned = false,
        bool bulk = false, bool nonBlocking = false, Func<MonsterObject, MonsterObject>? shape = null,
        IReadOnlyList<MonsterKitSkill>? ownedKit = null) =>
        SpawnPackMonster(0, player, variety, level, rarity, x, y, name, friendly, log, damagedLife, mods, alone, unrisen,
            rotation, extraStats, owned, ownedCurrent, ownedSkills, ownedMaximumLife, ownedMaximumEnergyShield,
            ownedEnergyShield, extraMods, scripted, ownedLooks, extraKit, ownedAdmission, ownedInitialDeath, placement,
            lifePercent, movement, attachTo, instanceOwned, bulk, nonBlocking, shape, ownedKit: ownedKit, presetId: presetId);

    /// <summary>The same, for a monster created running a client action (<see cref="MonsterObject.CurrentAction"/>) and optionally
    /// held non-blocking on the server until released. A separate overload so the primary signature stays binary-compatible with compiled mods.</summary>
    public static Task<uint> SpawnMonster(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, ActorAction? currentAction, bool noBodyUntilReleased = false,
        string? name = null, bool friendly = false, bool log = true, uint? damagedLife = null,
        MonsterModSet? mods = null, bool alone = true, bool? unrisen = null, float rotation = 0,
        IReadOnlyList<(uint Key, int Value)>? extraStats = null, Action<uint, SpawnedMonster>? owned = null, Func<bool>? ownedCurrent = null,
        IReadOnlyList<GrantedSkill>? ownedSkills = null,
        uint? ownedMaximumLife = null, uint ownedMaximumEnergyShield = 0,
        uint ownedEnergyShield = 0,
        MonsterModSet? extraMods = null, bool scripted = false, IReadOnlyList<VisibleItem>? ownedLooks = null, IReadOnlyList<MonsterKitSkill>? extraKit = null,
        Func<bool>? ownedAdmission = null, bool ownedInitialDeath = false,
        MonsterPlacement placement = MonsterPlacement.Proposed, int? lifePercent = null,
        MonsterMovement? movement = null, (uint Parent, string Bone, byte Kind, byte Flags)? attachTo = null, bool instanceOwned = false,
        bool bulk = false, bool nonBlocking = false, Func<MonsterObject, MonsterObject>? shape = null) =>
        SpawnPackMonster(0, player, variety, level, rarity, x, y, name, friendly, log, damagedLife, mods, alone, unrisen,
            rotation, extraStats, owned, ownedCurrent, ownedSkills, ownedMaximumLife, ownedMaximumEnergyShield,
            ownedEnergyShield, extraMods, scripted, ownedLooks, extraKit, ownedAdmission, ownedInitialDeath, placement,
            lifePercent, movement, attachTo, instanceOwned, bulk, nonBlocking, shape, ownedBaseData: null,
            currentAction: currentAction, noBodyUntilReleased: noBodyUntilReleased);

    /// <summary>The same, for an owned object whose create carries base data (owner, the object it came from, itself) and object
    /// flag 0x02, as the official servers' minions. A separate overload: the one above keeps its signature for compiled mods.</summary>
    public static Task<uint> SpawnMonster(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, Func<uint, IReadOnlyList<(uint Key, byte Kind, uint Value)>>? ownedBaseData,
        string? name = null, bool friendly = false, bool log = true, uint? damagedLife = null,
        MonsterModSet? mods = null, bool alone = true, bool? unrisen = null, float rotation = 0,
        IReadOnlyList<(uint Key, int Value)>? extraStats = null, Action<uint, SpawnedMonster>? owned = null, Func<bool>? ownedCurrent = null,
        IReadOnlyList<GrantedSkill>? ownedSkills = null,
        uint? ownedMaximumLife = null, uint ownedMaximumEnergyShield = 0,
        uint ownedEnergyShield = 0,
        MonsterModSet? extraMods = null, bool scripted = false, IReadOnlyList<VisibleItem>? ownedLooks = null, IReadOnlyList<MonsterKitSkill>? extraKit = null,
        Func<bool>? ownedAdmission = null, bool ownedInitialDeath = false,
        MonsterPlacement placement = MonsterPlacement.Proposed, int? lifePercent = null,
        MonsterMovement? movement = null, (uint Parent, string Bone, byte Kind, byte Flags)? attachTo = null, bool instanceOwned = false,
        bool bulk = false, bool nonBlocking = false, Func<MonsterObject, MonsterObject>? shape = null) =>
        SpawnPackMonster(0, player, variety, level, rarity, x, y, name, friendly, log, damagedLife, mods, alone, unrisen,
            rotation, extraStats, owned, ownedCurrent, ownedSkills, ownedMaximumLife, ownedMaximumEnergyShield,
            ownedEnergyShield, extraMods, scripted, ownedLooks, extraKit, ownedAdmission, ownedInitialDeath, placement,
            lifePercent, movement, attachTo, instanceOwned, bulk, nonBlocking, shape, ownedBaseData);

    internal static Task<uint> ReviveMonster(Player player, MonsterCatalog.Variety variety, byte level,
        MonsterRarity rarity, (int X, int Y) at, MonsterModSet original, MonsterModSet extraMods,
        Action<uint, SpawnedMonster>? onRevived = null, SpawnedMonster? corpse = null, bool bulk = false,
        Func<bool>? current = null, bool? unrisen = null, uint? from = null)
    {
        var affixes = MonsterModRolls.Create(MapWisps.AffixesForRevival(original), original.NameWords, rarity, level);
        var area = player.Area;
        return SpawnPackMonster(0, player, variety, level, rarity, at.X, at.Y, log: false, alone: false, bulk: bulk,
            unrisen: unrisen,
            mods: affixes, extraMods: extraMods, revivedFrom: original, ownedCurrent: current,
            ownedAdmission: () => (current is null || current()) && ReferenceEquals(player.Area, area)
                && (corpse is null
                || corpse is { Dead: true, CorpseConsumed: false } && !corpse.Ailments.Shattered
                && ReferenceEquals(area.Monsters.GetValueOrDefault(corpse.ObjectId), corpse)),
            owned: (_, monster) => MonsterBrains.SetAggro(monster, true),
            onAdmission: (id, monster) =>
            {
                // Here, not in owned: a risen one that waits buried (MonsterEmerge) never reaches owned.
                MarkRaised(area, corpse?.ObjectId ?? 0, id);
                if (corpse is not null) monster.NoRewards = monster.ExcludedFromRemaining = true;
                // The source (not saved) is set here too, before the caller's callback.
                monster.SpawnedBy = from ?? corpse?.ObjectId;
                // The body's own marks, so that no reviver makes a raised monster pay or count again.
                monster.NoRewards |= HasAppliedSource(original.AppliedSources, RaisedNoRewards);
                monster.ExcludedFromRemaining |= HasAppliedSource(original.AppliedSources, RaisedNotCounted);
                onRevived?.Invoke(id, monster);
                KeepRevivalMarks(monster);
            });
    }

    // Kept in the mods, which are saved and are all of a body that the Strongbox's revive hands back.
    const string RaisedNoRewards = "raised-no-rewards", RaisedNotCounted = "raised-not-counted";

    static void KeepRevivalMarks(SpawnedMonster monster)
    {
        var sources = monster.Mods.AppliedSources.ToList();
        if (monster.NoRewards && !sources.Contains(RaisedNoRewards)) sources.Add(RaisedNoRewards);
        if (monster.ExcludedFromRemaining && !sources.Contains(RaisedNotCounted)) sources.Add(RaisedNotCounted);
        if (sources.Count != monster.Mods.AppliedSources.Count)
            monster.Mods = monster.Mods with { AppliedSources = sources };
    }

    /// <summary>Spawns a hostile monster with its native pools and registers it in the encounter at admission.</summary>
    public static Task<uint> SpawnEncounterMonster(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, MonsterModSet extraMods, Func<bool> current, Action<uint> register) =>
        SpawnEncounterMonster(player, variety, level, rarity, x, y, extraMods, current, register, null);

    public static Task<uint> SpawnEncounterMonster(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, MonsterModSet extraMods, Func<bool> current, Action<uint> register,
        IReadOnlyList<(uint Key, int Value)>? extraStats) =>
        SpawnPackMonster(0, player, variety, level, rarity, x, y, alone: false, unrisen: false,
            extraMods: extraMods, ownedCurrent: current, extraStats: extraStats, bulk: true, register: register);

    static readonly Dictionary<uint, int>[] RandomImmunityEffects =
    [
        new() { [Stat.BaseCannotBeIgnited] = 1 },
        new() { [Stat.BaseCannotBeChilled] = 1 },
        new() { [Stat.BaseCannotBeFrozen] = 1 },
        new() { [Stat.BaseCannotBeShocked] = 1 },
        new() { [Stat.CannotBePoisoned] = 1 },
        new() { [Stat.BaseCannotBeStunned] = 1 },
    ];

    static bool HasAppliedSource(IReadOnlyList<string> sources, string source)
    {
        for (int i = 0; i < sources.Count; i++)
            if (string.Equals(sources[i], source, StringComparison.Ordinal)) return true;
        return false;
    }

    static bool IsMapBossVariety(Player player, MonsterCatalog.Variety variety)
    {
        return variety.BossHealthBar || MapScarabBosses.IsBoss(variety) || MapBeyond.IsBoss(variety)
            || IsAuthoredMapBoss(player, variety);
    }

    /// <summary>The area's own boss (its packs' bosses) or the map's boss fight witnesses: not a scarab's, Beyond's or
    /// another unique with a boss health bar.</summary>
    static bool IsAuthoredMapBoss(Player player, MonsterCatalog.Variety variety)
    {
        if (Packs.For(player.Layout.Id)?.Bosses is { Count: > 0 } areaBosses)
        {
            for (int i = 0; i < areaBosses.Count; i++)
                if (areaBosses[i] == variety.Row) return true;
        }
        if (MapRunOf(player) is { ItemRow: > 0 } run)
        {
            var witnesses = MapBossFights.Current.Witnesses(run.ItemRow);
            for (int i = 0; i < witnesses.Count; i++)
                if (string.Equals(witnesses[i], variety.Id, StringComparison.Ordinal)) return true;
        }
        return false;
    }


    /// <summary>Spawns a member of an encounter pack. Its pack identity is kept when the area restores the monster.</summary>
    public static Task<uint> SpawnEncounterPackMonster(Player player, int packId, MonsterCatalog.Variety variety,
        byte level, int x, int y) =>
        SpawnPackMonster(packId, player, variety, level, MonsterRarity.Normal, x, y, alone: false, unrisen: false, bulk: true);

    public static Task<uint> SpawnPossessedArchitect(Player player, MonsterCatalog.Variety variety,
        byte level, int x, int y, MonsterModSet grip, MonsterModSet? rewards, int? icon) =>
        SpawnPackMonster(0, player, variety, level, MonsterRarity.Unique, x, y, log: false, alone: false, bulk: true,
            extraMods: rewards, extraStats: icon is int row ? [(Stat.MonsterMinimapIcon, row)] : null,
            spawnAffixes: grip, owned: (id, monster) => MapTorment.RegisterSpawnedPossession(player, id, monster));

    public static Task<uint> SpawnInstancePackMember(Player player, MonsterCatalog.Variety variety, byte level,
        MonsterRarity rarity, (int X, int Y) cell, bool bulk, Func<bool> current, Action<uint, SpawnedMonster> admitted) =>
        SpawnPackMonster(0, player, variety, level, rarity, cell.X, cell.Y, alone: false, instanceOwned: true,
            bulk: bulk, log: false, ownedAdmission: current, onAdmission: admitted);

    // Hidden creates stay in the client roster, but cannot contact a flight until reveal.
    // Only consecutive hidden admissions at the same instant share the advance. A new command,
    // flight, relocation or unrelated admission reopens it, including at the same quantum.
    public sealed class HiddenMonsterBatch(Player player)
    {
        ProjectileRuntime? runtime;
        (long Flight, long Command) activity;
        long at, grid, motion;
        int version;

        internal bool NeedsAdvance()
        {
            if (player.Paused || player.ProjectileRuntime is not { Active: true } session) return true;
            var area = player.Area;
            return runtime != session.Runtime || at != Math.Max(session.Runtime.Now, ProjectileRuntime.Time(AreaTime(player)))
                || activity != session.Runtime.Activity || version != area.MonstersVersion
                || grid != area.Grid.Revision || motion != area.MonsterMotionRevision;
        }

        internal void BeforeAdmission()
        {
            runtime = !player.Paused && player.ProjectileRuntime is { Active: true } session ? session.Runtime : null;
            if (runtime is null) return;
            at = runtime.Now;
            activity = runtime.Activity;
            version = player.Area.MonstersVersion + 1;
            grid = player.Area.Grid.Revision + 1;
            motion = player.Area.MonsterMotionRevision;
        }

        public Task<uint> Spawn(MonsterCatalog.Variety variety, byte level, MonsterRarity rarity, int x, int y,
            ActorAction currentAction, float rotation, IReadOnlyList<(uint Key, int Value)>? extraStats,
            Func<MonsterObject, MonsterObject>? shape) =>
            SpawnPackMonster(0, player, variety, level, rarity, x, y, currentAction: currentAction,
                noBodyUntilReleased: true, unrisen: false, alone: false, scripted: true, instanceOwned: true,
                bulk: true, log: false, placement: MonsterPlacement.Established, rotation: rotation,
                extraStats: extraStats, shape: shape, hidden: this);
    }

    internal static Task<uint> SpawnPackMonster(int packId, Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, string? name = null, bool friendly = false, bool log = true,
        uint? damagedLife = null,
        MonsterModSet? mods = null, bool alone = true, bool? unrisen = null, float rotation = 0,
        IReadOnlyList<(uint Key, int Value)>? extraStats = null, Action<uint, SpawnedMonster>? owned = null,
        Func<bool>? ownedCurrent = null,
        IReadOnlyList<GrantedSkill>? ownedSkills = null,
        uint? ownedMaximumLife = null, uint ownedMaximumEnergyShield = 0,
        uint ownedEnergyShield = 0,
        MonsterModSet? extraMods = null, bool scripted = false, IReadOnlyList<VisibleItem>? ownedLooks = null,
        IReadOnlyList<MonsterKitSkill>? extraKit = null,
        Func<bool>? ownedAdmission = null, bool ownedInitialDeath = false,
        MonsterPlacement placement = MonsterPlacement.Proposed, int? lifePercent = null,
        MonsterMovement? movement = null, (uint Parent, string Bone, byte Kind, byte Flags)? attachTo = null,
        bool instanceOwned = false,
        bool bulk = false, bool nonBlocking = false,
        Func<MonsterObject, MonsterObject>? shape = null,
        Func<uint, IReadOnlyList<(uint Key, byte Kind, uint Value)>>? ownedBaseData = null,
        ActorAction? currentAction = null,
        bool noBodyUntilReleased = false,
        IReadOnlyList<MonsterKitSkill>? ownedKit = null, MonsterModSet? revivedFrom = null,
        Action<uint>? register = null,
        bool dropsAreaCard = false, float visualScale = 1, MonsterModSet? spawnAffixes = null, uint presetId = 0,
        bool animationSeedFromId = false,
        Action<uint, SpawnedMonster>? onAdmission = null, bool planned = false, Func<Action, bool>? admit = null,
        HiddenMonsterBatch? hidden = null) =>
        SpawnPackMonsterRestoring(packId, player, variety, level, rarity, x, y, name, friendly, log, damagedLife,
            mods, alone, unrisen, rotation, extraStats, owned, ownedCurrent, ownedSkills, ownedMaximumLife,
            ownedMaximumEnergyShield, ownedEnergyShield, extraMods, scripted, ownedLooks, extraKit, ownedAdmission,
            ownedInitialDeath, placement, lifePercent, movement, attachTo, instanceOwned, bulk, nonBlocking, shape,
            ownedBaseData, currentAction, noBodyUntilReleased, ownedKit, revivedFrom, register, dropsAreaCard,
            visualScale, spawnAffixes, presetId, animationSeedFromId, onAdmission, planned, admit, hidden);

    // SpawnPackMonster with a saved monster's life conversion. A method of its own name: internals are visible to
    // other assemblies, which keep the signature above.
    static async Task<uint> SpawnPackMonsterRestoring(int packId, Player player, MonsterCatalog.Variety variety,
        byte level, MonsterRarity rarity, int x, int y, string? name = null, bool friendly = false, bool log = true, uint? damagedLife = null,
        MonsterModSet? mods = null, bool alone = true, bool? unrisen = null, float rotation = 0,
        IReadOnlyList<(uint Key, int Value)>? extraStats = null, Action<uint, SpawnedMonster>? owned = null, Func<bool>? ownedCurrent = null,
        IReadOnlyList<GrantedSkill>? ownedSkills = null,
        uint? ownedMaximumLife = null, uint ownedMaximumEnergyShield = 0,
        uint ownedEnergyShield = 0,
        MonsterModSet? extraMods = null, bool scripted = false, IReadOnlyList<VisibleItem>? ownedLooks = null, IReadOnlyList<MonsterKitSkill>? extraKit = null,
        Func<bool>? ownedAdmission = null, bool ownedInitialDeath = false,
        MonsterPlacement placement = MonsterPlacement.Proposed, int? lifePercent = null,
        MonsterMovement? movement = null, (uint Parent, string Bone, byte Kind, byte Flags)? attachTo = null, bool instanceOwned = false,
        // An area's population (PopulateArea) is created in bulk: its create carries the wake and its glow, and the
        // producer does not wait for the birth, which on a lockstep client is a frame per monster.
        bool bulk = false, bool nonBlocking = false,
        // The create's own shape where its variety's row does not say (a mercenary's team, states and build); it is what the
        // instance keeps for a later player too.
        Func<MonsterObject, MonsterObject>? shape = null,
        Func<uint, IReadOnlyList<(uint Key, byte Kind, uint Value)>>? ownedBaseData = null,
        // The action the client creates the monster running (MonsterObject.CurrentAction): in its create, and in the create a
        // client that joins later gets, until the caller changes the instance's record (MonsterOrigins).
        ActorAction? currentAction = null,
        // No body on the server (no living collision: SpawnedMonster.NonBlocking) until the caller sets NonBlocking false;
        // unlike nonBlocking the client keeps the type's blocking, for a monster whose client action holds its collision.
        bool noBodyUntilReleased = false,
        IReadOnlyList<MonsterKitSkill>? ownedKit = null, MonsterModSet? revivedFrom = null, Action<uint>? register = null,
        bool dropsAreaCard = false, float visualScale = 1, MonsterModSet? spawnAffixes = null, uint presetId = 0, bool animationSeedFromId = false,
        Action<uint, SpawnedMonster>? onAdmission = null, bool planned = false, Func<Action, bool>? admit = null,
        HiddenMonsterBatch? hidden = null,
        // A saved monster's SavedMonster.LifeConvertedToShield; null on a new spawn, which reads monster_es_enabled.
        bool? savedConversion = null)
    {
        // Flag 0x02 wakes the object in its create, which only the owned branch sends that way; the other one wakes it separately.
        if (ownedBaseData is not null && owned is null) throw new ArgumentException("base data needs an owned spawn", nameof(ownedBaseData));
        movement ??= MonsterMovement.Default;
        bool mapStorm = !friendly && Sirus.IsMapStorm(variety);
        nonBlocking |= mapStorm;
        var modulePlan = !friendly && rarity == MonsterRarity.Unique && !scripted
            ? GameEvents.ResolveScriptedMonster(player, variety, level) : null;
        if (modulePlan is not null)
        {
            scripted = true;
            extraKit = BossKits.WithExtra(modulePlan.Kit, extraKit);
        }
        if (!friendly && SyntheteMark.IsTurret(player.Layout.Id, variety.Row))
        {
            scripted = true;
            extraKit = BossKits.WithExtra(extraKit ?? [], [SyntheteMark.TurretSkill(player, variety, level)]);
        }
        // A hostile unique (a Rogue Exile, a kept one too) holds the weapons its variety names, as Izaro's are given.
        if (ownedLooks is null && !friendly && rarity == MonsterRarity.Unique && variety.Weapons.Count > 0) ownedLooks = variety.Weapons;
        uint id;
        // Under the lock the projectile visuals and ground art take ids under: minions spawn from their own loop.
        if (!CurrentGameWork || player.Closed || player.LeavingArea || ownedCurrent is not null && !ownedCurrent()) return 0;
        // The instance's own monsters (not a player's minions or allies; a monster's summons are) take the instance's ids: every client has
        // them under the same id, and whoever runs the instance next keeps them (SharedMonsters.cs).
        id = presetId != 0 ? presetId : !friendly || instanceOwned ? player.Instance.World.NewMonsterId() : player.TakeObjectId();
        int bodySize = Math.Clamp(variety.ObjectSize - 1, -1, 127);
        // Kitava's immobile body stands in the pit. Its model and model-space contact tracks share the room point.
        var kitava = friendly ? null : player.Layout.Id switch
        {
            KitavaActTen.Area when KitavaActTen.IsBody(variety) => KitavaActTen.FixedAnchor(player),
            KitavaActFive.Area when KitavaActFive.IsBody(variety) => KitavaActFive.FixedAnchor(player),
            _ => null,
        };
        if (kitava is { }) (x, y, rotation) = (kitava.X, kitava.Y, kitava.Angle);
        else if (placement == MonsterPlacement.Proposed && bodySize >= 0)
        {
            bool Floor(int cx, int cy) => player.Layout.WalkableFor(cx, cy, bodySize) && !player.Barrier.Contains((cx, cy));
            if (CollisionEscape.Find((x, y), player.Layout.GridW, player.Layout.GridH, Floor,
                player.MonsterPlacementBlockers(id), moverSize: bodySize) is { } clear) (x, y) = clear;
        }
        // A monster that rises from the ground starts waiting to rise, unless it was kept after rising (MonsterEmerge.cs).
        var emerge = friendly && DropBearAmbush.IsUrsa(variety) ? EmergeKind.None : Emerges.Kind(variety, rarity);
        bool waits = emerge != EmergeKind.None && (unrisen ?? true);
        bool dropBear = DropBearAmbush.IsUrsa(variety) && !friendly;
        // Its mods (MonsterMods.cs): the kept ones, else rolled for its rarity. They set its life, hit, speed and defences.
        // A planned pack can already have affixes, but its first spawn still needs auras and area grants.
        bool freshMods = planned || mods is null || revivedFrom is not null;
        if (mods is null || (revivedFrom is null && (!friendly || ownedSkills is null)))
            mods = MonsterModsFor(player, variety, level, rarity, mods, alone);
        if (spawnAffixes is not null)
            mods = mods with { Mods = [.. mods.Mods, .. spawnAffixes.Mods], Effects = mods.Effects.Plus(spawnAffixes.Effects) };
        // Passive species mods (ModsKeys + Special_ModsKeys + area-tier Part1/Part2/Endgame_ModsKeys) compose into
        // Effects once per monster (tracked by SpeciesApplied so SavedMonster re-entry never stacks them again).
        (Dictionary<uint, int>? Stats, List<ushort>? Rows) auras = default;
        long pilferedStolen = 0;
        if (!friendly)
        {
            (mods, auras, _) = PrepareHostileMods(player, variety, level, rarity, mods, ref extraMods, packId, x, y, revivedFrom, freshMods, out pilferedStolen);
        }
        else if (extraMods is not null)
        {
            if (mods.ShrineBuffRows is null && extraMods.ShrineBuffRows is { Count: > 0 } granted)
                mods = mods with { ShrineBuffRows = granted, Effects = mods.Effects.Plus(extraMods.Effects) };
            else
                mods = mods with { Effects = mods.Effects.Plus(extraMods.Effects) };
            extraMods = null;
        }
        int baseLife = Monsters.BaseLife(variety, level) ?? 100;
        var soulPack = friendly ? null : UnionOfSoulsPackForSpawn(player, packId, rarity, mods.Effects);
        int soulStacks = soulPack?.Deaths ?? 0;
        // Corpse damage that uses unscaled life keeps the spawn's solo value even if party membership changes.
        uint? lifeWithoutParty = null;
        int party = friendly || mods.Effects[Stat.MonsterNoAdditionalPlayerScaling] != 0
            || HasAppliedSource(mods.AppliedSources, "PartyLife") ? 0 : PartyMonsterLife(player, rarity);
        if (party > 0)
        {
            lifeWithoutParty = UnionOfSoulsMaximum(mods.Effects, baseLife, level, soulStacks);
            mods = mods with
            {
                Effects = mods.Effects.Combine(new Dictionary<uint, int> { [Stat.MaximumLifePlusPct] = party }),
                AppliedSources = [.. mods.AppliedSources, "PartyLife"],
            };
        }
        uint life = UnionOfSoulsMaximum(mods.Effects, baseLife, level, soulStacks);
        bool shieldConversion = !friendly && (savedConversion ?? MonsterEsEnabled)
            && mods.Effects[Stat.MaximumLifePctToConvertToMaximumEnergyShield] > 0;
        if (shieldConversion)
        {
            life = mods.Effects.LifeAfterConversion(life);
            if (lifeWithoutParty is uint solo) lifeWithoutParty = mods.Effects.LifeAfterConversion(solo);
        }
        if (ownedMaximumLife is uint ownLife) life = ownLife;
        // A part of its full life (Izaro's later Aspirant's Trials start with what the earlier ones left).
        if (lifePercent is int percent and < 100) damagedLife = Math.Max(1u, (uint)((ulong)life * (uint)Math.Max(0, percent) / 100));
        // The type supplies the animated object; Game_MONSTER_AO=1 also sends the variety's first AOFiles path (Animated
        // bit0), which is not needed.
        string? ao = Environment.GetEnvironmentVariable("Game_MONSTER_AO") == "1" ? variety.AnimatedObject : null;
        ushort team = friendly ? (ushort)0 : MapScarabPacks.IsTraitor(variety) ? (ushort)2 : (ushort)1;
        // Its attack: the variety's first granted effect (Hungry Corpse: Melee) at its level, with the variety's attack time,
        // reach and the level's damage as the skill's final stats (11-skills.md §7).
        // The mods' damage and speed: the rarity's more damage per hit and faster attacks with that much less damage, the
        // affixes' increased damage, attack speed and extra elemental / chaos damage (MonsterModEffects.Hit).
        var (baseMin, baseMax) = Monsters.BaseDamage(variety, level) ?? (1, 1);
        var catalog = SkillsFor(player);
        // The King's actors keep their first granted effect, reach and official ids: KingInMists.cs plays their actions
        // itself. Every other monster takes its combat effect (MavenNucleus.CombatEffect).
        bool kingActor = KingInMists.IsActor(variety);
        bool brine = BrineKing.IsBoss(variety);
        // The Shaper, the Elder and Sirus are scripted fights too (AtlasBosses.cs, ShaperFight.cs, ElderFight.cs,
        // SirusFight.cs): their record's swing is their basic skill, and every other skill of their kit is played by their
        // controller through its own id.
        bool atlas = AtlasBosses.IsBoss(variety);
        // An owned kit is the whole of what the monster plays: its first entry is the default attack too, never the variety's own.
        bool hasOwnedKit = ownedKit is { Count: > 0 } && !scripted && !kingActor && !brine && !atlas;
        int? mapCoreEffect = MapVolatileExplosion(variety.Id);
        string? chaserEffect = SpawnChaserEffectFor(variety.Id, friendly);
        int kamikazeEffect = mapCoreEffect is null && !hasOwnedKit && chaserEffect is not null
            ? catalog.EffectRow(chaserEffect) : -1;
        int effect = mapCoreEffect is int explosion ? explosion
            : kamikazeEffect >= 0 ? kamikazeEffect
            : hasOwnedKit ? ownedKit![0].Effect
            : brine ? BrineKing.MeleeEffect : atlas ? AtlasBosses.BasicEffect(variety)
            : !kingActor ? MavenNucleus.CombatEffect(catalog, variety)
            : variety.GrantedEffects is [int firstEffect, ..] ? firstEffect : -1;
        bool rangedAttack = kingActor
            ? effect >= 0 && (catalog.IsRangedAttack(effect) || variety.RangedWeapon && catalog.IsAttack(effect))
            : MonsterAttackIsRanged(catalog, variety, effect);
        // Mortars and encounter-specific projectiles have their own art and release clips. Ordinary weapon
        // attacks resolve after the skill has been shaped, so they cannot replace a special action.
        var projectile = rangedAttack ? MavenNucleus.Shot(catalog, effect) : null;
        if (effect == MonsterCandidateCues.ViperCausticSpark && variety.Row == 7817)
            projectile = BossKits.ArtShot(catalog, effect, level);
        if (friendly && owned is not null && rangedAttack) projectile ??= catalog.MonsterProjectile(effect, includeWeaponAttacks: true);
        if (projectile is not null)
        {
            int extraProj = mods.Effects.AdditionalProjectiles;
            double aoeScale = mods.Effects.AreaScaleFactor;
            if (extraProj > 0 || aoeScale != 1.0)
            {
                int nextCount = Math.Max(1, projectile.Count) + extraProj;
                double nextSpread = nextCount > 1 && projectile.SpreadRadians == 0 ? 0.45 : projectile.SpreadRadians;
                projectile = projectile with
                {
                    Count = nextCount,
                    SpreadRadians = nextSpread,
                    AreaRadius = projectile.AreaRadius > 0 ? projectile.AreaRadius * aoeScale : projectile.AreaRadius,
                };
            }
        }
        // A summoning skill (the Immolator's) brings its monsters whenever the player is within its aggro range, at its
        // own cast time; it deals no hit.
        var summon = hasOwnedKit ? MonsterSummonOf(catalog, effect, level)
            : variety.GrantedEffects is [int summonEffect, ..] ? MonsterSummonOf(catalog, summonEffect, level) : null;
        // A totem whose body would have nothing to do is no summon: the monster would cast and nothing would rise.
        if (summon is { Effect: >= 0 } && BossKits.BodyAttack(player, Monsters.Find(summon.Variety.ToString()), level, summon.Effect, 0x4000) is null) summon = null;
        // A monster whose effect is a spell (the King's Death Effigy, fetish hazards) needs cast-time stats,
        // not the melee attack duration; the client crashed in its cast-duration path when the actor record carried only
        // attack stats (0xc0000005, live 2026-10-31).
        bool spell = effect >= 0 && catalog.EffectStats(effect, level)
            .Any(s => s.Item1 == Stat.CastingSpell && s.Item2 != 0);
        // Level-scaled native stats for ordinary monster skills (spell elemental base damage, cast/attack speed
        // modifiers, spell_maximum_action_distance_+%, cooldown). Cached per (effect, level).
        var nativeStats = !kingActor && !brine && !atlas && effect >= 0
            ? NativeMonsterSkillStats(catalog, effect, level) : null;
        // A ranged attack reaches its variety's MaximumAttackDistance (a Sand Spitter's 30): the monster walks up to that
        // before it shoots, as GGG's do. A ranged spell uses MonsterSpellReach (capped to on-screen range and scaled by
        // spell_maximum_action_distance_+% instead of the 105–135 cell MaxAgroRange); summoners and Maven/Nucleus keep
        // their aggro reach. An encounter that knows better gives its own share of the attack distance (MonsterMovement.Reach).
        double RangedAttackReach()
        {
            int maxDist = effect >= 0
                ? catalog.EffectStats(effect, level).FirstOrDefault(s => s.Item1 == Stat.MainHandBaseMaximumAttackDistance).Item2
                : 0;
            return maxDist > 0 ? Math.Max(variety.AttackRange, Math.Min(variety.AggroRange, maxDist)) : variety.AttackRange;
        }
        double reach = movement.Reach is double share ? variety.AttackRange * share
            : summon is not null ? Math.Max(variety.AttackRange, variety.AggroRange)
            : rangedAttack && !kingActor && spell ? MonsterSpellReach(catalog, variety, effect,
                NativeMonsterStat(nativeStats, Stat.SpellMaximumActionDistancePlusPct)) * MonsterSpellReachFactor(mods.Effects)
            : rangedAttack && !kingActor ? RangedAttackReach()
            : variety.AttackRange;
        if (NativeMonsterStat(nativeStats, Stat.SkillRangePlusPct) is int rangePct and > -100 and not 0)
            reach *= Math.Max(0, 1 + rangePct / 100d);
        double swing = !kingActor && effect >= 0 && (catalog.IsSpell(effect)
            || NativeMonsterStat(nativeStats, Stat.CastTimeOverridesAttackDuration) != 0) && catalog.CastTimeMs(effect) > 0
            ? catalog.CastTimeMs(effect) / 1000.0 : variety.AttackMs / 1000.0;
        // A retained default attack bypasses BossKits.AttackFor. Scale the same wheel clip before applying mods.
        bool wheelDefault = MonsterNativeCombatCues.UsesBoulder(variety, effect);
        if (wheelDefault) swing = MonsterNativeCombatCues.WheelClipSeconds;
        double attackSeconds = summon is { CastSeconds: > 0 } ? summon.CastSeconds
            : kingActor || brine || atlas ? mods.Effects.AttackSeconds(swing, spell)
            : NativeActionSeconds(mods.Effects, swing, spell, nativeStats);
        double cooldownSeconds = !kingActor && !brine && !atlas && summon is null && effect >= 0 && (rangedAttack || spell)
            ? catalog.CooldownMs(effect, catalog.MonsterEffectLevel(effect, level)) / 1000.0 : 0;
        var baseDamage = !kingActor && !brine && !atlas && spell
            ? MonsterSpellBaseDamage(nativeStats, baseMin, baseMax, 1.0)
            : DamagePacket.Of(DamageType.Physical, baseMin, baseMax);
        // A monster whose native stats carry the splash stat (1255,
        // support_melee_splash_damage_+%_final) deals that much less with every hit.
        if (NativeMonsterStat(nativeStats, Stat.SupportMeleeSplashDamagePlusPctFinal) is var splashMore and not 0)
            baseDamage = baseDamage.Scale(Math.Max(0, 1 + splashMore / 100d));
        if (NativeMonsterStat(nativeStats, Stat.SkillLightningDamagePctToConvertToChaos) is > 0 and var lightningToChaos)
            baseDamage = baseDamage.Convert(new DamageConversion().AddSkill(DamageType.Lightning, DamageType.Chaos, lightningToChaos));
        if (NativeMonsterStat(nativeStats, Stat.DaressoAttackComboPhysicalDamagePctToAddAsCold) is > 0 and var comboCold)
            baseDamage = baseDamage.Convert(new DamageConversion().AddGain(DamageType.Physical, DamageType.Cold, comboCold));
        // The King's two forms carry the official MeleeAtAnimationSpeedUnique ids (0x4001 humanoid, 0x4000 treant);
        // 0x0102 is the player/generic default attack and has no matching clip on their rigs.
        ushort skillId = KingInMists.IsBoss2(variety) ? KingInMists.Boss2AttackSkill
            : KingInMists.IsBoss3(variety) ? KingInMists.Boss3AttackSkill
            : summon is null && !kingActor && effect >= 0 && catalog.ActionHash(effect) is ushort hash ? (ushort)(hash & 0x3fff)
            : SkillCatalog.FirstSkillId;
        int skillPhysicalToFire = NativeMonsterStat(nativeStats, Stat.SkillPhysicalDamagePctToConvertToFire);
        int skillPhysicalToCold = NativeMonsterStat(nativeStats, Stat.SkillPhysicalDamagePctToConvertToCold);
        int skillPhysicalToLightning = NativeMonsterStat(nativeStats, Stat.SkillPhysicalDamagePctToConvertToLightning);
        var attack = new MonsterAttack(skillId, attackSeconds, reach,
            mods.Effects.Hit(baseDamage, level, skillPhysicalToFire, skillPhysicalToCold, skillPhysicalToLightning,
                applyConversionScaling: !friendly))
        {
            Spell = spell,
            DamageMoreVsBurning = NativeMonsterStat(nativeStats, Stat.FlameWhipDamagePlusPctFinalVsBurningEnemies),
            GrantsFrenzyOnHit = effect >= 0 && SkillCatalog.ActionTypeId(effect) == "Frenzy",
            FrenzyPhysicalDamagePerCharge = effect == BossKits.VaultHunterFrenzyEffect
                ? NativeMonsterStat(nativeStats, Stat.PhysicalDamagePlusPctPerFrenzyCharge) : 0,
            FrenzyAttackSpeedPerCharge = effect == BossKits.VaultHunterFrenzyEffect
                ? NativeMonsterStat(nativeStats, Stat.BaseAttackSpeedPlusPctPerFrenzyCharge) : 0,
            FrenzyMoreAttackDamagePerCharge = NativeMonsterStat(nativeStats, Stat.FrenzySkillAttackDamagePlusPctFinalPerFrenzyCharge),
            FrenzyMoreAttackSpeedPerCharge = NativeMonsterStat(nativeStats, Stat.FrenzySkillAttackSpeedPlusPctFinalPerFrenzyCharge),
            AlwaysStuns = NativeMonsterStat(nativeStats, Stat.AlwaysStun) != 0,
            CannotBeStunnedDuringAction = NativeMonsterStat(nativeStats, Stat.SkillCannotBeStunned) != 0
                || NativeMonsterStat(nativeStats, Stat.BaseCannotBeStunned) != 0,
            CannotDieDuringAction = NativeMonsterStat(nativeStats, Stat.LeapSlamCannotDieDuringAction) != 0,
            CannotBeBlockedDodgedOrSuppressed = NativeMonsterStat(nativeStats, Stat.CannotBeBlockedOrDodgedOrSuppressed) != 0,
            Ailments = nativeStats is null ? default : IncomingAilmentSettings(NativeMonsterStatReader(nativeStats)),
            Debuffs = nativeStats is not null
                ? BossKits.NativeHitDebuffs(catalog, effect, NativeMonsterStatReader(nativeStats))
                : [],
            Effect = effect >= 0 ? effect : null,
            HitDebuffs = nativeStats is null ? [] : MonsterSkillHitDebuffs(NativeMonsterStatReader(nativeStats)),
            UnnerveOnHitPct = NativeMonsterStat(nativeStats, Stat.ChanceToUnnerveOnHitPct),
            CooldownSeconds = cooldownSeconds,
            Scripted = kingActor || brine || atlas,
            StationaryAttack = wheelDefault,
            // A weapon/item in the off hand, not a shield (ItemStances 10), quiver (9), or bow's left-hand model (Type 0x68).
            // Check variety.Weapons too: dual-wielding monsters like Overseer Krow equip both hands on the client and alternate hands.
            DualWielding = (ownedLooks ?? variety.Weapons).Any(l => l.Slot == 1 && l.Stance is not (9 or 10 or 0xff))
                || (ownedLooks is null && HasOffHandWeapon(variety)),
            Ranged = rangedAttack,
            Projectile = projectile,
            Summon = summon,
            Storm = effect >= 0 ? MonsterStormOf(catalog, effect, level) : null,
            LaunchFrames = effect >= 0 ? catalog.LaunchFrames(catalog.EffectId(effect)) : null,
            ReleaseEffect = projectile is null || effect < 0 ? null : effect,
            Release = wheelDefault ? MonsterNativeCombatCues.BoulderRelease(variety, effect)
                : projectile is null || effect < 0 ? null : MonsterReleaseFor(player, variety, effect, level, projectile),
        };
        if (!attack.Scripted && effect >= 0)
        {
            string? effectId = catalog.EffectId(effect);
            if ((variety.Row, effect) is (2445, 925) or (5993, 6004)
                || BossKits.IsDelayedBlast(effectId) || BossKits.ActionGround(effectId, ActionClasses.OfEffect(effect)) is not null)
                attack = BossKits.Shaped(player, variety, level, effect, attack) ?? attack;
        }
        if (mapCoreEffect is int coreEffect) attack = MapVolatileCoreAttack(player, variety, level, skillId, mods.Effects, coreEffect);
        else if (effect == MonsterCandidateCues.ViperCausticSpark && variety.Row == 7817)
        {
            // Stat set 921 scales only the cloud. A normal monster's fallback physical hit would be spurious.
            int Get(uint key) => NativeMonsterStat(nativeStats, key);
            attack = attack with
            {
                Damage = DamagePacket.Empty,
                Ground = new("CausticCloud", Get(Stat.GroundCausticArtVariation),
                    new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = Get(Stat.BaseProjectileGroundCausticCloudDamagePerMinute) },
                    Get(Stat.ProjectileGroundCausticCloudRadius), Get(Stat.BaseProjectileGroundEffectDuration) / 1000d)
            };
        }
        else if (chaserEffect is not null)
        {
            attack = EssenceInsectAttack(player, level, skillId, mods.Effects, chaserEffect);
            // A Tormented Spirit's touch rebuilds the attack from KitSource.Damage, which must then be the blast's own,
            // not the physical fallback of a blast without a spell pair. The chasers main already had keep theirs.
            if (AddedChaserEffectFor(variety.Id) is not null)
                baseDamage = SuicideBlastDamage(EssenceInsectStats(player, level, chaserEffect).Stats);
        }
        else if (effect == TempleScholarIncinerate && BossKits.Shaped(player, variety, level, effect, attack) is { } incinerate)
            attack = incinerate with { Seconds = attack.Seconds * TempleIncinerateStageCount };
        else if (friendly && !baseDamage.IsZero)
        {
            int attackLevel = effect < 0 ? 1 : catalog.MonsterEffectLevel(effect, level);
            double effectiveness = catalog.DamageCoefficients(effect, attackLevel).Added / 10000d;
            TrackFriendlyAttackDamage(attack, baseDamage, mods.Effects, level, effectiveness);
        }
        if (!friendly && !scripted)
            attack = WithOrdinaryWeaponShot(player, variety, level, attack, mods.Effects.AdditionalProjectiles);
        var skill = effect >= 0
            ? catalog.FindByRow(attack.SkillId, effect, level,
                MonsterActionSkillStats(player, effect, level, attack, mods.Effects)) : null;
        // A boss with stages also has the skill that changes them (Hillock's sword extract, BossFights). A scripted
        // encounter drives its own phases: the built-in stage would heal it and fight the controller for its actions.
        var stage = scripted || atlas ? null : BossFights.For(variety.Id);
        // Do not add skill_is_non_pathing: 0x141e94900 skips cancelling the running MoveTo (0x141e96fe0) for non-pathing
        // skills, so a chasing boss would keep walking through its stage animation on the client and snap back after.
        // The stage sends ActionStartedNow (0x1ab + 0x1ac) at the monster's own cell so MoveTo cancels the chase, hits
        // goal at once, and starts the stage immediately in both lockstep and predictive modes.
        var stageSkill = skill is not null && stage is not null
            ? SkillsFor(player).FindByRow(StageSkillId, stage.SkillEffect, level, WithBehaviourVariation(player, stage.SkillEffect,
                (attack with { SkillId = StageSkillId, Seconds = stage.CastSeconds }).Stats()))
            : null;
        // The King in the Mists needs its whole granted-effect list on the actor, not only the default attack: each 0x1ab
        // names one of these ids (KingInMists.cs). The three Mystic Fetishes likewise need their hazard list, because the
        // official server sends those actions to the fetish actor.
        var scriptedSkills = MonsterControllers.SkillsFor(
            new(player, variety, level, attack, skill));
        // A monster the campaign places as a boss, one with a bar of its own, or a hostile unique (a Rogue Exile), and that
        // has no encounter controller: it plays the rest of its granted effects through the ordinary AI (BossKits). Ordinary
        // Normal/Magic/Rare multi-skill monsters use the cached MonsterKits template so casters, summoners, chargers, leapers,
        // flicker-strikers and charge-ralliers play their retail kits instead of falling back to MeleeAtAnimationSpeed.
        bool ownKit = ownedKit is { Count: > 0 } && !scripted && scriptedSkills is null;
        var kit = ownKit ? ownedKit!
            : scripted || scriptedSkills is not null ? (IReadOnlyList<MonsterKitSkill>)[]
            : BossKits.Kit(player, variety, level, effect, attack, unique: !friendly && rarity == MonsterRarity.Unique,
                modifiers: mods.Effects, mapDamage: 1.0);
        bool fromOrdinaryKit = false;
        if (kit.Count == 0 && !friendly && !scripted && mapCoreEffect is null && !IsChasingSuicideMonster(variety.Id)
            && scriptedSkills is null && extraKit is not { Count: > 0 })
        {
            var (ordinaryKit, ordinaryAuraStats, ordinaryAuraRows) = MonsterKits.ForOrdinary(player, variety, level, effect,
                mods.Effects, 1.0, applyAuraStats: freshMods && auras.Stats is null);
            if (ordinaryKit.Count > 0) { kit = ordinaryKit; fromOrdinaryKit = true; }
            if (freshMods && auras.Stats is null && ordinaryAuraStats.Count > 0)
                mods = mods with { Effects = mods.Effects.Combine(ordinaryAuraStats) };
            if ((auras.Rows is null || auras.Rows.Count == 0) && ordinaryAuraRows.Count > 0)
                auras = (auras.Stats ?? new Dictionary<uint, int>(), [.. ordinaryAuraRows]);
        }
        // Populate Monster.ot innate damaging ailment penalties on hostile monsters only (never player minions),
        // after MonsterKits.ForOrdinary so unmodified Normal monsters keep their zero-allocation kit fast path.
        if (!friendly) mods = MonsterModEffects.WithHostileInnateAilmentPenalties(mods);
        // An extra-only kit (the essence spells on a monster with no kit of its own) starts with the monster's own attack:
        // BossKits.Choose replaces the attack with a kit entry on every pass, so without that entry the essence rare lost
        // its melee and only ever cast the kit's cooldown spells — or, given an instant summon, swung that at nothing.
        var primaryTemplate = attack;
        bool seedPrimary = kit.Count == 0 && !scripted && skill is not null;
        if (seedPrimary && extraKit is { Count: > 0 })
            kit = [new MonsterKitSkill(effect, attack with { SkillId = (ushort)0x4000 }, 0)];
        // A caller's extra specials (a summon's own usable kit, BossKits.SummonKit) append to the built kit.
        bool refreshKit = !friendly && !scripted && !ownKit && scriptedSkills is null && ownedSkills is null
            && (kit.Count > 0 || skill is not null || extraKit is { Count: > 0 });
        var combinedKit = BossKits.WithExtra(kit, refreshKit && extraKit is { Count: > 0 }
            ? MonsterKits.ApplyMods(extraKit, mods.Effects, level, 1) : extraKit);
        bool useOrdinarySkillsCache = fromOrdinaryKit;
        if (!ReferenceEquals(combinedKit, kit)) { fromOrdinaryKit = false; useOrdinarySkillsCache = false; }
        kit = combinedKit;
        if (!scripted && !ownKit && scriptedSkills is null && ownedSkills is null
            && (MonsterKitHooks.HasAttackOverrides || MonsterKitHooks.HasKitCustomizers))
        {
            var tormentGrants = !friendly && mods.Mods.Count > 0 ? WithTormentGrants(player, mods, null) : null;
            var customizeCtx = new MonsterKitHooks.KitCustomizeContext(player, variety, level, rarity, friendly, mods.Effects);
            if (kit.Count > 0)
            {
                var customized = MonsterKitHooks.CustomizeKit(customizeCtx, kit, stageSkill is not null, tormentGrants);
                if (!ReferenceEquals(customized, kit))
                {
                    kit = customized;
                    useOrdinarySkillsCache = false;
                }
            }
            else if (skill is not null && (MonsterKitHooks.HasAttackOverride(variety.Id, effect) || MonsterKitHooks.HasKitCustomizers))
            {
                IReadOnlyList<MonsterKitSkill> seed = [new MonsterKitSkill(effect, attack with { SkillId = (ushort)0x4000 }, 0)];
                var customized = MonsterKitHooks.CustomizeKit(customizeCtx, seed, stageSkill is not null, tormentGrants);
                if (!ReferenceEquals(customized, seed))
                {
                    kit = customized;
                    useOrdinarySkillsCache = false;
                }
            }
        }
        if (kit.Count > 0 && kit[0].Effect == effect)
            attack = kit[0].Attack;
        // The kit's first entry is the effect the default attack uses, given its own id in the kit: the actor needs that
        // list, not a second copy of the default attack under the hash-derived id. The stage skill stays: it is 0x0103.
        IReadOnlyList<GrantedSkill>? kitSkills = kit.Count > 0
            ? (useOrdinarySkillsCache
                ? MonsterKits.SkillsForOrdinary(player, variety, level, kit, mods.Effects)
                : BossKits.SkillsOf(player, variety, level, kit, mods.Effects))
            : null;
        var skills = scriptedSkills is { Count: > 0 } ? scriptedSkills
            : kitSkills is not null ? (stageSkill is null ? kitSkills : [.. kitSkills, stageSkill])
            : skill is null ? null : stageSkill is null ? [skill] : [skill, stageSkill];
        if (ownedSkills is not null) skills = ownedSkills;
        if (skills is not null) skills = MonsterCombos.WithChildSkills(player, variety, level, kit, skills, mods.Effects);
        if (skills is not null) skills = Yugul.AddSkills(player, variety, level, skills);
        if (skills is not null) skills = SolarisLunaris.AddSkills(player, variety, level, skills);
        // A low-life suicide monster's kit leaves its blast out (the kits drop suicide effects); the actor carries it
        // too when the client data builds it, so the swapped action names a skill the actor has (MonsterPlanPhases.cs
        // SwapToLowLifeSuicideLocked).
        if (skills is not null && !friendly && LowLifeSuicideEffectFor(variety.Id) is { } lowLifeBlast
            && catalog.EffectRow(lowLifeBlast) is var lowLifeRow && LowLifeSuicideSkillId(catalog, lowLifeRow) is ushort lowLifeId
            && !skills.Any(s => s.Id == lowLifeId))
        {
            var blastAttack = EssenceInsectAttack(player, level, lowLifeId, mods.Effects, lowLifeBlast);
            if (catalog.FindByRow(lowLifeId, lowLifeRow, level,
                    MonsterActionSkillStats(player, lowLifeRow, level, blastAttack, mods.Effects)) is { } lowLifeSkill)
                skills = [.. skills, lowLifeSkill];
        }
        if (!friendly && mods.Mods.Count > 0) skills = WithTormentGrants(player, mods, skills);
        List<(uint, int)>? stats = skill is null ? null : [.. (kit.Count > 0 ? kit[0].Attack : attack).Stats()];
        // The final maximum too: the client applies no modifier of its own (as for the player's maximum_life), so without it
        // the life bars kept the base maximum and a unique showed full until its life fell below it (live 2026-10-21).
        foreach (var stat in MonsterModClientStats(mods.Effects, life, baseLife).Concat(extraStats ?? [])) (stats ??= []).Add(stat);
        if (soulStacks > 0)
        {
            stats ??= [];
            stats.RemoveAll(stat => stat.Item1 == Stat.ActorScalePlusPct);
            stats.Add((Stat.ActorScalePlusPct, UnionOfSoulsScale(mods.Effects, soulStacks)));
        }
        bool sirusHomeArena = player.Layout.Id == Sirus.Area;
        if (DoedreSewers.IsBoss(variety) || sirusHomeArena && Sirus.IsActor(variety)) (stats ??= []).Add((Stat.HideMiniLifeBar, 1));
        // Kosis and Omniphobia are spawned with ownership callbacks for encounter tracking, but when the spawner does
        // not supply an explicit owned maximum Energy Shield (0), their shield still comes from MonsterTypes/base ES
        // and variety mods (Kosis: ES 50% type + 15% life as ES; Omniphobia rows 8442/8444: ES 500% type).
        bool nativeShield = owned is null || (!friendly && ownedMaximumEnergyShield == 0);
        uint maximumEnergyShieldValue = nativeShield
            ? friendly ? 0 : ComputeMonsterMaxEnergyShield(variety, level, baseLife, life, mods.Effects,
                shieldConversion && ownedMaximumLife is null)
            : NativeEnergyShield(ownedMaximumEnergyShield);
        uint energyShieldValue = maximumEnergyShieldValue == 0 ? 0
            : nativeShield ? InitialMonsterEnergyShield(mods.Effects, maximumEnergyShieldValue)
            : Math.Min(maximumEnergyShieldValue, NativeEnergyShield(ownedEnergyShield));
        if (maximumEnergyShieldValue > 0 && Stat.MaximumEnergyShield is var maximumEnergyShield
            && (stats is null || !stats.Any(s => s.Item1 == maximumEnergyShield)))
            (stats ??= []).Add((maximumEnergyShield, (int)maximumEnergyShieldValue));
        bool waitingForBanditChoice = !friendly && BanditChoices.In(player) is { } bandit
            && bandit.Variety == variety.Id && variety.ComponentsOrBase.Contains("NPC") && BanditChoices.Held(player, bandit);
        bool waitingKraityn = waitingForBanditChoice && player.Layout.Id == EarlyActBossPolish.BrokenBridge;
        bool kraitynGuard = !friendly && player.Layout.Id == EarlyActBossPolish.BrokenBridge
            && AllowedBanditCampGuards.Contains(variety.Id);
        if (waitingKraityn || kraitynGuard && BanditChoices.Held(player, BanditChoices.Kraityn))
            rotation = EarlyActBossPolish.FaceKraitynGate(player, x, y, rotation);
        var bespokeStates = (player.Layout.Id == Sirus.Area ? Sirus.StartStates(variety) : null)
            ?? DoedreSewers.StartStates(variety) ?? DepravedTrinity.StartStates(variety)
            ?? (player.Layout.Id == "2_6_15" ? BrineKing.StartStates(variety) : brine ? variety.StateMachine?.Set("rock_mode", 1) : null)
            ?? MavenNucleus.StartStates(variety, player.Layout.Id) ?? MapBeyond.StartStates(variety) ?? AtlasBosses.StartStates(variety) ?? BossKits.StartStates(variety);
        var states = bespokeStates
            ?? (!scripted && shape is null && MonsterControllers.For(variety) is null
                ? MonsterStates.DefaultVisibleStates(variety, variety.StateMachine)
                : variety.StateMachine);
        if (MonsterKitHooks.HasStateProviders)
            states = MonsterKitHooks.ApplyStateTransitions(variety, states);
        bool carriesBoulder = MonsterNativeCombatCues.IsBoulderCarrier(variety);
        if (carriesBoulder) states = states?.Set(MonsterNativeCombatCues.BoulderState, 1);
        // Owned corpses carry Actor's dead pose (first clip) in the create. A living start followed by a
        // life update would play a fresh death, including for corpses placed from items.
        uint initialLife = Math.Min(damagedLife ?? life, life);
        uint wireLife = owned is null ? Math.Max(1u, life) : ownedInitialDeath ? 0 : initialLife;
        ushort animationSeed = animationSeedFromId
            ? (ushort)(id & 0xffff)
            : (ushort)(((id * 2654435761u) ^ ((uint)variety.Hash16 << 16)) >> 16);
        if (!animationSeedFromId && animationSeed == 0) animationSeed = 1;
        bool isAlliedMinion = friendly && !instanceOwned && !scripted && owned is not null;
        if (GameEvents.MonsterName.Any) name = GameEvents.NameMonster(player, variety.Id, rarity, level, friendly, name);
        bool asleep = (owned is null || bulk) && FarFromPlayers(player, (x, y));
        bool caerBlaiddPack = !friendly && rarity == MonsterRarity.Unique && CaerBlaidd.IsFinalPack(player, variety);
        byte transitionState = ElderGuardianStartState(player, variety, DominusEncounter.StartState(player, variety,
            BossKits.StartState(variety, SolarisLunaris.StartState(player, variety, MonsterEmerge.CreateState(variety, emerge, waits)))));
        var monster = new MonsterObject(x, y, wireLife, variety.ComponentsOrBase, ao, rarity, name, states,
            CaerBlaidd.StartState(player, caerBlaiddPack, transitionState), team, skills, stats)
        {
            // Awake on creation (0x02) inside any player's 15×15-tile wake zone; asleep (0x00) outside so far monsters
            // stream in cleanly in the outer 21×21-tile ring and wake via StepAreaWake without 1-frame wake lag.
            BaseData = ownedBaseData?.Invoke(id) ?? [], ObjectFlags = asleep ? (byte)0 : (byte)0x02,
            Mods = mods.Mods, NameWords = mods.NameWords, LifeData = variety.LifeData, Chain = variety.Chain, Rotation = rotation, Equipped = ownedLooks ?? variety.Weapons,
            EnergyShield = energyShieldValue,
            Mana = wireLife > 0 ? (uint)(200 + level * 15) : 0u,
            StatsTrailingFloat = 3.0f,
            StatsTrailingFlag = 1,
            ActorStance = waitingKraityn ? BanditChoices.KraitynRelaxed
                : carriesBoulder ? MonsterNativeCombatCues.BoulderStance
                : ShavronneBrutusEncounter.StartsRestrained(player, variety) ? ShavronneBrutusEncounter.CradleStance
                : MonsterCandidateCues.IsMalice(variety) ? MonsterCandidateCues.MaliceDeathStance : Arakaali.Stance(player, variety),
            AnimationSeed = animationSeed,
            HasDialogue = waitingForBanditChoice,
            Blocking = !nonBlocking && variety.PositionedBlocking,
            IsMinion = isAlliedMinion,
            CurrentAction = currentAction,
            Parent = attachTo?.Parent ?? 0, Bone = attachTo?.Bone ?? "<root>",
            AttachKind = attachTo?.Kind ?? EffectObject.AttachWithoutRotation, AttachFlags = attachTo?.Flags ?? 0,
        };
        if (!friendly && !scripted && owned is null && rarity is MonsterRarity.Normal or MonsterRarity.Magic)
            visualScale *= 0.95f + (int)((id * 2654435761u) % 11u) * 0.01f;
        if (visualScale != 1) monster = monster with { Scale = visualScale };
        if (shape is not null) monster = shape(monster);
        // A restored Reef or non-campaign Brine King snapshot can still carry the original dormant state.
        monster = BrineKing.EnsureTargetable(player.Layout.Id, variety, monster);
        if (monster.Skills is { Count: > byte.MaxValue }) return 0;
        // The effect behind each actor skill id, so a mod's command can play one of the monster's own skills by the
        // GrantedEffects Id the client shows (AtlasBosses.ActorAction). Derived from the actor's actual skills list so
        // scripted bosses (scriptedSkills), kit skills, stage skills, ownedSkills and added boss skills all match what the
        // client received on the actor.
        IReadOnlyList<(int Effect, ushort Id)> skillIds = monster.Skills is null ? []
            : [.. monster.Skills.Select(s => catalog.EffectsPerLevel((int)s.EffectsPerLevelRow) is { } ge
                ? (ge.Effect, s.Id) : (-1, (ushort)0)).Where(x => x.Item1 >= 0)];
        // A monster type needs a level: 0x20 registers "<Id>@<level>" (once per connection), the 0x2bb type is its hash.
        if (QuestKillCommitOutput is { } output)
            output.Add(new([], "quest phase monster type", Kind: PlayerMinions.OutputKind.MonsterType,
                MonsterType: ((ushort)variety.Row, level)));
        else
        {
            // A type the client already has needs no send, and so no turn at the gate: holding the gate while waiting
            // for the combat lock stalled the next cast behind the monster AI, 297 ms on one spawn (live 2026-11-17).
            // In the area's frame, register via Area.Delta (Kind.Message, WorldOrder.First) so every party member
            // receives 0x0020 before the 0x02bb create (WorldOrder.Last) in the same frame.
            await EnsureMonsterTypeSent(player, variety, level, ownedCurrent);
        }
        uint type = InstanceEntities.ObjectTypeHash(MonsterObject.TypePath(variety.Id, level));
        // The client multiplies this monster's pathing speed by its own roll in the variety's range, drawn from [id, type]
        // (MonsterSpeedRoll.cs); the walk estimate uses the same speed so arrival, swing range and contact agree with it.
        int speedRoll = MonsterSpeedRoll.Percent(id, type, variety);
        double walkSpeed = mods.Effects.MovementSpeed(variety.MovementSpeed) * MonsterSpeedRoll.Factor(speedRoll) * movement.SpeedFactor;
        // An owned spawn must not send a native object and then lose its roster callback across reload.
        // Commit the neutral identity with its create/wake bytes at one current send gate.
        bool admitted = false;
        bool admitAtCreate = owned is not null || register is not null || onAdmission is not null;
        byte[] create = InstanceEntities.CreateObject(id, type, monster.Blob());
        string? createLog = !log ? null :
            $"0x02bb create {rarity}{(friendly ? " friendly" : "")}{(waits ? $" {emerge.ToString().ToLowerInvariant()}" : "")} monster 0x{id:x} {variety}{(name is null ? "" : $" \"{name}\"")} type=0x{type:x8} at ({x}, {y}), life {life}, speed {walkSpeed:0.##}{(speedRoll == 0 ? "" : $" (roll {speedRoll:+0;-0}%)")}, components {string.Join(", ", variety.ComponentsOrBase)}";
        if (admitAtCreate)
        {
            await SendWorldCreate(player, id, () =>
            {
                using (ProjectileMutation(player))
                {
                    if (!CurrentGameWork || player.Closed || player.LeavingArea || ownedCurrent is not null && !ownedCurrent()) return null;
                    if (ownedAdmission is not null && !ownedAdmission()) return null;
                    if (admit is null) AddMonsterLocked();
                    else if (!admit(AddMonsterLocked)) return null;
                    admitted = true;
                    // Buffs the admission set (an owned callback's) go in the create, not after it: a client buff class
                    // that hooks the entity's activation (the Maven's stasis look) acts only then (AreaBuffs.TakeForCreate).
                    return player.Area.Buffs.TakeForCreate(id) is { } buffs
                        ? InstanceEntities.CreateObject(id, type, (monster with { CreateBuffs = buffs }).Blob()) : create;
                }
            }, createLog, wake: !asleep && (monster.ObjectFlags & 0x02) == 0,
                awaitBirth: !bulk);
            if (!admitted) return 0;
        }
        else
        {
            // Any monster far from every player starts asleep (ObjectFlags 0x00) until StepAreaWake wakes it at the
            // 15×15-tile boundary. In-zone monsters start awake (ObjectFlags 0x02) so no separate 0x01a9 follows.
            ushort glow = MonsterRarityBuffs.Row(rarity) ?? 0;
            if (!await SendWorldCreate(player, id, () => create, createLog,
                wake: !asleep && (monster.ObjectFlags & 0x02) == 0, awaitBirth: !bulk)) return 0;
            // A magic or rare monster's glow is a buff of its own (MonsterRarityBuffs.cs), ended at death (ClearCorpseRarityLook).
            if (glow != 0) player.Area.Buffs.Set(id, new(glow));
            if (asleep && log) Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} {variety} created asleep: far from the player");
        }
        // Its weapons' stance: the client picks it only when the equipment changes (InstanceEntities.MonsterEquipmentUpdate).
        // Defer for sleeping monsters until StepAreaWake wakes them, avoiding 0x02bc on unawakened objects.
        if (!asleep && InstanceEntities.MonsterEquipmentUpdate(id, monster) is { } stance)
        {
            await SendWorldRecord(player, id, stance, !log ? null : $"0x02bc monster 0x{id:x} equipment (its stance)");
            EquipmentStancesShown(player).Add(id);
        }
        // A magic or rare monster's glow is a buff of its own (MonsterRarityBuffs.cs), ended at death (ClearCorpseRarityLook).
        // An area's population sends it with the create, above.
        if (admitAtCreate && MonsterRarityBuffs.Row(rarity) is ushort ownedGlow) player.Area.Buffs.Set(id, new(ownedGlow));
        if (mods.ShrineBuffRows is { } shrineRows)
            foreach (ushort row in shrineRows) player.Area.Buffs.Set(id, BuffRows.Spec(row, id, null));
        ShowAstralTouched(player, id, mods);
        if (auras.Rows is { Count: > 0 }) await MonsterSkills.ShowAuras(player, id, auras.Rows, log);
        if (log && mods.Affixes.Any()) Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} mods: {MonsterModRolls.Describe(mods)}" +
            (mods.NameWords.Count > 0 ? $", named {MonsterModRolls.NameOf(mods.NameWords)}" : ""));
        if (log && attack.Projectile is { } shot)
            Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ranged attack projectile {shot.Metadata} ({shot.Speed} units/s{(shot.Lobbed ? ", mortar" : "")})");
        if (!admitAtCreate)
            using (ProjectileMutation(player, advance: hidden?.NeedsAdvance() ?? true))
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || ownedAdmission is not null && !ownedAdmission()) return 0;
                hidden?.BeforeAdmission();
                AddMonsterLocked();
            }
        if (mods.Effects[Stat.NumberOfWispTypesOnMonster] > 0)
            using (ProjectileMutation(player))
                if (player.Area.Monsters.TryGetValue(id, out var empowered)) MapWisps.Show(player, id, empowered);
        void AddMonsterLocked()
        {
            var made = new SpawnedMonster($"{variety.Name}@{level}", player.NewMonsterWalk(id, x, y, walkSpeed, bodySize, rarity == MonsterRarity.Unique, movement.ThroughBodies),
                ResolveMonsterAggroRange(variety.AggroRange, mods), Math.Max(2, variety.ObjectSize + 1), life)
            {
                PackId = packId,
                DropsAreaCard = dropsAreaCard,
                MaxLifeWithoutParty = lifeWithoutParty,
                LifeConvertedToShield = shieldConversion && ownedMaximumLife is null,
                SpawnAnchor = (x, y),
                PresentationChanged = MonsterPresentationNotifier(player.Frames, id),
                Asleep = asleep,
                Attack = skill is null && kit.Count == 0 ? null : kit.Count > 0 ? kit[0].Attack : attack,
                // Ordinary kit templates can be shared. Only a private copy may receive a spirit's modifiers.
                Kit = refreshKit ? kit.ToArray() : kit,
                KitSource = !refreshKit ? null : fromOrdinaryKit ? new(effect, null, DamagePacket.Empty, 0, null)
                    : new(effect, primaryTemplate, baseDamage, swing, nativeStats) { Extra = extraKit, SeedPrimary = seedPrimary },
                // A continuation-only entry (played by a script, never chosen) is saved complemented (~effect): see OwnedKit.
                OwnedSkillEffects = ownKit ? kit.Select(k => k.ContinuationOnly ? ~k.Effect : k.Effect).ToArray() : null,
                SkillIds = skillIds, Hostile = !friendly, Level = level, Rarity = rarity, Movement = movement,
                // The native Transitionable makes this actor collidable once its descent completes.
                Variety = dropBear ? variety with { PositionedBlocking = true } : variety,
                Scripted = scripted || !friendly && atlas || mapStorm,
                DamageImmune = mapStorm,
                NoRewards = mapStorm,
                ExcludedFromRemaining = mapStorm,
                NonBlocking = nonBlocking || noBodyUntilReleased || (dropBear && waits),
                AlliedMinion = isAlliedMinion,
                OwnerId = isAlliedMinion ? player.Id : null,
                Life = initialLife, Stage = stageSkill is null ? null : stage, States = monster.StateMachine,
                SpawnFacingRadians = monster.Rotation, ActorStance = monster.ActorStance, FixedElevationZ = monster.FixedHeight?.F,
                HitAnimations = Monsters.TakeHit(variety.Id), Mods = mods, SpeedRoll = speedRoll,
                Threshold = QuestsOf(player).ThresholdOf(player.Layout.Id, variety.Id),
                CannotBeStunned = !friendly && (KingInMists.IsBoss(variety) || scripted || atlas),
                KingPhaseLocked = !friendly && KingInMists.IsBoss2(variety),
                KingGrace = !friendly && KingInMists.IsBoss(variety),
                FetishGrace = !friendly && KingInMists.IsFetish(variety),
                // The thresholds the Atlas bosses change phase at (by boss family, AtlasBosses.Phases).
                LifePhases = modulePlan?.LifeThresholds is { Count: > 0 } ? new(modulePlan.LifeThresholds) : !friendly && brine && player.Layout.Id == BrineKing.Area ? new([75, 50, 25]) : !friendly && atlas ? AtlasBosses.Phases(variety, level, player.Layout.Id) : !friendly && DepravedTrinity.IsBoss(variety) ? new([66, 33]) : !friendly ? (Yugul.Phases(player, variety) ?? Arakaali.Phases(player, variety) ?? (player.Layout.Id == Sirus.Area ? Sirus.Phases(variety) : null) ?? KitavaActFive.Phases(variety) ?? KitavaActTen.Phases(variety)) : null,
                EntranceGrace = waitingForBanditChoice || !friendly && (brine && player.Layout.Id == "2_6_15" || player.Layout.Id == Sirus.Area && Sirus.IsActor(variety) || KitavaActFive.IsActor(variety) || KitavaActTen.IsActor(variety) || DepravedTrinity.IsBoss(variety) || VaalOversoul.IsBoss(variety) || DoedreSewers.IsBoss(variety)
                    || atlas && player.Layout.Id == "MapWorldsPrimordialBoss4" && AtlasBosses.IsEaterOfWorlds(variety)
                    || player.Layout.Id == DominusEncounter.Area && variety.Id == DominusEncounter.DominusP1 && !DominusEncounter.IsP1Started(player)
                    || player.Layout.Id == SolarisLunaris.Area && (SolarisLunaris.IsBody(variety) || SolarisLunaris.IsCelestial(variety))),
            };
            // Combat may start while the spawn is being sent. Recheck before holding a newly admitted guard.
            if (kraitynGuard && BanditChoices.Held(player, BanditChoices.Kraityn))
                made.EntranceGrace = true;
            if (!friendly && made.LifePhases is null) RestoreChimeraPhases(player, variety, made);
            if (owned is null && (MapFinalGasp.Applies(player, rarity, friendly, scripted) || MapFinalGasp.Carries(mods, friendly))) MapFinalGasp.Arm(player, id, made);
            if (friendly && !instanceOwned) made.RememberOriginOwner(player);
            // Set revival rules before the monster enters either the active or the buried roster.
            if (hidden is not null) made.ProjectileUntargetable = made.EntranceGrace = true;
            onAdmission?.Invoke(id, made);
            AdmitSoulEaterCarrierLocked(player.Area, id, made);
            MonsterEmerge.AddLocked(player, id, made, emerge, waits);
            ShowHybridWidow(player.Area, id, variety);
            if (made.Binding is not null) player.MonsterAdmitted(id, made);
            if (Rosters.TryGetValue(player.Area, out var roster)) roster.Admit(player.Area, id, made);
            TrackMapBossSpawn(player, id, made);
            if (!friendly) made.LifePhases ??= MalachaiEncounter.Phases(player.Layout.Id, variety.Id)
                ?? SareshPhase.Phases(player.Layout.Id, variety);
            SpawnedMonster? addedMonster = null;
            if (player.Area.Monsters.TryGetValue(id, out var added))
            {
                addedMonster = added;
                if (!friendly)
                {
                    if (maximumEnergyShieldValue > 0) InitMonsterEnergyShield(player.Area, added, maximumEnergyShieldValue);
                    RegisterMonsterAuraCarrier(player.Area, added);
                    if (variety.Row == 2675) BindingRelics.GetValue(player.Area, _ => new()).Add(id);
                    if (caerBlaiddPack) CaerBlaidd.Register(player, id, added);
                    InitMonsterAegisLocked(player, id, added);
                    if (MapLabyrinthTotems.IsTotem(variety.Row))
                        MapLabyrinthTotems.Register(player.Area, id, added, variety, MapLabyrinthTotems.BaseRow(variety.Row) == MapLabyrinthTotems.EndlessHazard
                            ? NativeMonsterSkillStats(SkillsFor(player), MapLabyrinthTotems.MovementEffect, level) : null);
                }
                if (added.Hostile && hidden is null)
                    RegisterForScheduler(player.Area, id, added, AreaTime(player));
                if (mapStorm) Sirus.RegisterMapStorm(player, id, added);
                if (owned is not null) owned(id, added);
                if (!friendly && player.Layout.Id.StartsWith("MapWorldsElder_", StringComparison.Ordinal))
                    ElderGuardianSpawned(player, id, added);
                if (!friendly) ApplyPackLeaderMinionModsLocked(player.Area, added);
                if (!friendly) GameHooks.RunMonsterSpawned(player, id, added);
                register?.Invoke(id);
            }
            else if (!friendly && player.Area.DormantRoster.TryGetValue(id, out var dormantMonster))
                GameHooks.RunMonsterSpawned(player, id, dormantMonster);
            // Owned callbacks and league hooks can change allegiance, expiry, exclusions and mods.
            if (Rosters.TryGetValue(player.Area, out var current))
            {
                current.Changed.Add(id);
                if (addedMonster is not null)
                {
                    current.IndexMods(id, addedMonster);
                    current.NextExpiry = Math.Min(current.NextExpiry, addedMonster.ExpiresAt);
                }
            }
            if (!friendly && rarity == MonsterRarity.Unique)
                MapPilfering.TrackBoss(player, id, made, pilferedStolen);
            // Spawn callbacks may have changed stance/elevation/state on the live monster; the replay origin must match.
            var live = addedMonster ?? (player.Area.DormantRoster.TryGetValue(id, out var dormant) ? dormant : made);
            var originMonster = monster with
            {
                ActorStance = live.ActorStance,
                FixedHeight = MonsterFlight.ToFixedHeight(live.FixedElevationZ),
                StateMachine = live.States ?? monster.StateMachine,
            };
            if (friendly && !instanceOwned) player.MinionOrigins[id] = new(type, originMonster, (ushort)variety.Row, level, rarity);
            else
            {
                player.Instance.World.MonsterOrigins[id] = new(type, originMonster, (ushort)variety.Row, level, rarity);
                if (soulPack is not null
                    && (player.Area.Monsters.GetValueOrDefault(id) ?? player.Area.DormantRoster.GetValueOrDefault(id)) is { } packmate)
                    RegisterUnionOfSoulsMember(player.Area, soulPack, id, packmate, baseLife, party);
            }
        }
        if (waits) WatchBuried(player);
        // A kept monster that was hit: its life as a hit sets it (0x1b1).
        if (owned is null && damagedLife < life)
            await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, damagedLife.Value), !log ? null : $"0x01b1 monster 0x{id:x} life {damagedLife}/{life}");
        if (!friendly && QuestKillCommitOutput is null)
            await BrineKing.EnsureArenaMiddleAsync(player, variety);
        if (!friendly && MonsterControllers.For(variety) is { } controller
            && player.Area.Monsters.TryGetValue(id, out var boundMonster))
            await controller.Bind(player, id, boundMonster);
        // A monster the area did not have until now (a summon, a quest's, a kept instance's): the overlay's count changes.
        await SendRemainingMonsters(player);
        return id;
    }

    static (MonsterModSet Mods, (Dictionary<uint, int>? Stats, List<ushort>? Rows) Auras, IReadOnlyList<ushort>? NewShrineRows)
        PrepareHostileMods(Player player, MonsterCatalog.Variety variety, byte level, MonsterRarity rarity,
            MonsterModSet mods, ref MonsterModSet? extraMods, int packId, int x, int y,
            MonsterModSet? revivedFrom, bool freshMods, out long pilferedStolen, int auraEffect = -1)
    {
        pilferedStolen = 0;
        // Accumulate effect additions into a single mutable dictionary and build MonsterModEffects once on flush,
        // eliminating 4–12 intermediate Dictionary<uint, int> clones per monster spawn.
        Dictionary<uint, int>? pendingEffects = null;
        void AddStat(uint stat, int delta)
        {
            if (delta == 0) return;
            pendingEffects ??= new Dictionary<uint, int>(mods.Effects.Ids);
            pendingEffects[stat] = pendingEffects.GetValueOrDefault(stat) + delta;
        }
        void AddDict(IReadOnlyDictionary<uint, int> extra)
        {
            if (extra.Count == 0) return;
            foreach (var (id, value) in extra)
                if (value != 0)
                {
                    pendingEffects ??= new Dictionary<uint, int>(mods.Effects.Ids);
                    pendingEffects[id] = pendingEffects.GetValueOrDefault(id) + value;
                }
        }
        void FlushEffects()
        {
            if (pendingEffects is null) return;
            mods = mods with { Effects = new MonsterModEffects(pendingEffects) };
            pendingEffects = null;
        }
        int CurrentStat(uint stat) => pendingEffects is not null ? pendingEffects.GetValueOrDefault(stat) : mods.Effects[stat];

        if (MonsterSpeciesModsEnabled && !mods.SpeciesApplied)
        {
            bool isMap = MapDevices.IsMapArea(player.Layout.Hash);
            int tier = Monsters.AreaTier(player.Layout.Id, player.Layout.Hash, isMap);
            var speciesRows = DaressoKaomEncounters.SelectGladiatorMods(player.Layout.Id, variety,
                MonsterCatalog.SpeciesModsForArea(variety, tier));
            if (speciesRows.Count > 0)
            {
                var speciesEffects = MonsterModRolls.SpeciesEffects(speciesRows, AreaRng(player));
                AddDict(speciesEffects.Ids);
            }
            mods = mods with { SpeciesApplied = true };
        }
        var mapMods = MapModsOf(player);
        int? wisps = extraMods?.SpawnAreaStats?.TryGetValue(MapWisps.CountStat, out int count) == true ? count : null;
        if (MapWisps.MayApplyForSpawn(player, revivedFrom, wisps))
        {
            FlushEffects();
            mods = MapWisps.ApplyForSpawn(player, variety, mods, packId, x, y, revivedFrom, wisps);
        }
        if (mapMods is not null)
        {
            FlushEffects();
            mods = MapInfluence.MonsterMods(variety, mods, mapMods);
            if (freshMods && revivedFrom is null)
                mods = MapInfluence.OriginatorMonsterMods(player, mods, mapMods, packId);
            if (rarity == MonsterRarity.Rare && mapMods.Get(Stat.MapRareMonstersShaperTouched) > 0)
                mods = MapAmbushes.ShaperTouched(mods);
        }
        const string titanicTreasures = "TitanicTreasures";
        if (freshMods && rarity == MonsterRarity.Unique && !mods.AppliedSources.Contains(titanicTreasures)
            && mapMods?.Get(Stat.MapUniqueMonsterDifficultyTankinessPlusPct) is int toughnessBonus and > 0)
        {
            AddStat(MonsterToughness, toughnessBonus);
            mods = mods with { AppliedSources = [.. mods.AppliedSources, titanicTreasures] };
        }
        // Kept bodies already contain both the encounter and the map rolls. For a new body (or an in-place activation
        // that only received encounter shrines at friendly spawn), install encounter shrines first so the map chooses
        // only from the remaining templates and never re-rolls on RestoreMonster.
        bool rollShrines = mods.ShrineBuffRows is null;
        if (extraMods?.ShrineBuffRows is { Count: > 0 } granted)
        {
            if (rollShrines)
            {
                AddDict(extraMods.Effects.Ids);
                mods = mods with { ShrineBuffRows = granted };
            }
            extraMods = null;
        }
        IReadOnlyList<ushort>? newShrineRows = null;
        if (rarity == MonsterRarity.Unique && (rollShrines || freshMods) && !HasAppliedSource(mods.AppliedSources, "MapUniqueShrines"))
        {
            if (mapMods?.Get(Stat.MapUniqueMonstersHaveXShrineEffects) is int shrineCount and > 0)
            {
                FlushEffects();
                int beforeCount = mods.ShrineBuffRows?.Count ?? 0;
                mods = RollMonsterShrineBuffs(mods, shrineCount, AreaRng(player));
                if (mods.ShrineBuffRows is { Count: > 0 } rolledShrines && rolledShrines.Count > beforeCount)
                    newShrineRows = [.. rolledShrines.Skip(beforeCount)];
            }
            mods = mods with { AppliedSources = [.. mods.AppliedSources, "MapUniqueShrines"] };
        }
        // A hostile unique keeps its auras up (a Rogue Exile's Hatred, Haste): their stats are its own from the spawn, and
        // a kept one keeps them in its mods.
        var auras = rarity == MonsterRarity.Unique ? MonsterSkills.Auras(SkillsFor(player), variety, level, auraEffect) : default;
        if (freshMods && !HasAppliedSource(mods.AppliedSources, "HostileSpawnGrants"))
        {
            bool changed = false;
            if (auras.Stats is { Count: > 0 }) { AddDict(auras.Stats); changed = true; }
            if (GameEvents.SpawnStatsOf(player, variety.Id, rarity) is { } spawnStats)
            {
                AddDict(spawnStats);
                changed = true;
            }
            if (changed)
                mods = mods with { AppliedSources = [.. mods.AppliedSources, "HostileSpawnGrants"] };
        }
        // Additional encounter scaling composes with rolled rarity and map effects.
        if (extraMods is not null)
        {
            AddDict(extraMods.Effects.Ids);
            extraMods = null;
        }
        if (mapMods is not null)
        {
            const string titanicScarab = "ScarabUniqueMonsters1";
            if (rarity == MonsterRarity.Unique && mapMods.PackSize is > 0 and var packSize
                && !mods.AppliedSources.Contains(titanicScarab))
            {
                int damage = mapMods.Get(Stat.MapUniqueMonsterDamagePlusPctPerPackSize);
                int toughness = mapMods.Get(Stat.MapUniqueMonsterTankinessPlusPctPerPackSize);
                int itemRarity = mapMods.Get(Stat.MapUniqueMonsterItemRarityPlusPctPermyriadPerPackSize);
                int itemQuantity = mapMods.Get(Stat.MapUniqueMonsterItemQuantityPlusPctPermyriadPerPackSize);
                if (damage != 0 || toughness != 0 || itemRarity != 0 || itemQuantity != 0)
                {
                    AddStat(Stat.DamagePlusPct, ActorScale.Saturate((long)packSize * damage));
                    AddStat(MonsterToughness, ActorScale.Saturate((long)packSize * toughness));
                    AddStat(Stat.FromLeagueItemRarityPlusPctPermyriad, ActorScale.Saturate((long)packSize * itemRarity));
                    AddStat(Stat.FromLeagueItemQuantityPlusPctPermyriad, ActorScale.Saturate((long)packSize * itemQuantity));
                    mods = mods with { AppliedSources = [.. mods.AppliedSources, titanicScarab] };
                }
            }
            const string titanicLegend = "ScarabUniqueMonsters3";
            if (rarity == MonsterRarity.Unique && mapMods.Get(Stat.MapUniqueMonsterXAdditionalMods) is > 0 and var legendAffixes
                && !mods.AppliedSources.Contains(titanicLegend))
            {
                FlushEffects();
                mods = MonsterModRolls.AddRareAffixes(mods, variety, level, legendAffixes, AreaRng(player), packId == 0,
                    MonsterSpawnTag(player, variety));
                mods = mods with { AppliedSources = [.. mods.AppliedSources, titanicLegend] };
            }
            var mapLeague = LeagueFor(player);
            if (!HasAppliedSource(mods.AppliedSources, "MapMods"))
            {
                // A workshop applies its explicit boss bonus to the area's own Omnitect.
                // Temple runs don't qualify for the separate Atlas map-tier multipliers below.
                if (rarity == MonsterRarity.Unique && mapMods.Get(Stat.MapPacksAreMechanicalTotems) > 0
                    && !MapDevices.IsMapArea(player.Layout.Hash) && Packs.For(player.Layout.Id)?.Bosses.Contains(variety.Row) == true)
                    AddDict(MapBossEffects(mapMods));
                int regen = rarity switch
                {
                    MonsterRarity.Normal => mapMods.Get(Stat.MapNormalMonsterLifeRegenerationRatePerMinutePct),
                    MonsterRarity.Magic => mapMods.Get(Stat.MapMagicMonsterLifeRegenerationRatePerMinutePct),
                    MonsterRarity.Rare => mapMods.Get(Stat.MapRareMonsterLifeRegenerationRatePerMinutePct),
                    _ => 0,
                };
                if (regen != 0) AddStat(Stat.LifeRegenerationRatePerMinutePct, regen);
                if (MapMonsterEffects(mapMods, mapLeague) is { Count: > 0 } mapStats)
                    AddDict(mapStats);
                if (AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash))
                {
                    FlushEffects();
                    mods = mods with
                    {
                        Effects = global::VaalSideAreas.MonsterEffects(mods.Effects, mapMods, rarity == MonsterRarity.Unique
                            && global::VaalSideAreas.IsBoss(player.Layout.Id, variety, mapMods)),
                    };
                }
                // "Monsters are Immune to a random Status Ailment or Stun" (Maelstrom of Chaos): one each, picked at its spawn.
                if (mapMods.Get(Stat.MapMonstersImmuneToARandomStatusAilmentOrStun) > 0)
                    AddDict(RandomImmunityEffects[Random.Shared.Next(RandomImmunityEffects.Length)]);
                mods = mods with { AppliedSources = [.. mods.AppliedSources, "MapMods"] };
            }
            RegisterAreaMapMods(player.Area, mapMods, mapLeague);
        }
        // Full life: the client derives the base from the level (MonsterCatalog.BaseLife); the mods' maximum goes on its Stats.
        // A unique map boss also has the map's and the map-boss table's life and damage increases (MonsterMapBossDifficulty
        // and MonsterMapDifficulty, both adding to map_hidden_monster_life_+%_final / map_hidden_monster_damage_+%_final):
        // level 83 is 20.73× life (109 + 1864 = +1973%), 1.15× damage (15 + 0 = +15%), applied once via mods.Effects.
        bool mapBoss = rarity == MonsterRarity.Unique
            // A tiered boss arena entered directly from a map retains the parent map's boss scaling.
            && (MapDevices.IsMapArea(player.Layout.Hash)
                || MapRunOf(player) is { DirectEntry: true, Area.TierStats: true, ReturnTo: { } parent }
                    && MapDevices.IsMapArea(parent.Area))
            && IsMapBossVariety(player, variety);
        if (mapBoss)
        {
            FlushEffects();
            mods = MapAstralTouched(player, variety, mods);
        }
        if (mapBoss && !HasAppliedSource(mods.AppliedSources, "MapBossDifficulty"))
        {
            if (mapMods is not null && mapMods.Get(Stat.MapAstrolabeBossRewardAndDifficulty) > 0
                && mapMods.Get(Stat.MapAtlasMissionNumCompletedMapsInRegion) is > 0 and var completed
                && CompletionBosses(player.Layout.Id).Contains(variety.Row))
            {
                AddStat(MonsterModCatalog.EncounterLifeStat, completed * 30);
                AddStat(Stat.DamagePlusPct, completed * 20);
                AddStat(Stat.BaseItemFoundQuantityPlusPct, completed * 25);
                AddStat(Stat.BaseItemFoundRarityPlusPct, completed * 25);
            }
            if (mapMods is not null)
                AddDict(MapBossEffects(mapMods));
            var (bossLifePct, bossDamagePct, mapLifePct, mapDamagePct) = Monsters.MapBossDifficultyPct(level);
            bool hasMapTier = CurrentStat(MonsterModCatalog.MapHiddenLifeStat) != 0
                || CurrentStat(MonsterModCatalog.MapHiddenDamageStat) != 0;
            int addLife = bossLifePct + (hasMapTier ? 0 : mapLifePct);
            int addDamage = bossDamagePct + (hasMapTier ? 0 : mapDamagePct);
            if (addLife != 0) AddStat(MonsterModCatalog.MapHiddenLifeStat, addLife);
            if (addDamage != 0) AddStat(MonsterModCatalog.MapHiddenDamageStat, addDamage);
            mods = mods with { AppliedSources = [.. mods.AppliedSources, "MapBossDifficulty"] };
        }
        if (mapBoss)
        {
            if (HasAppliedSource(mods.AppliedSources, MapPilfering.AppliedSource))
                pilferedStolen = -1;
            else if (MapPilfering.SpawnEffects(player, variety, out pilferedStolen) is { Count: > 0 } pilferEffects)
            {
                AddDict(pilferEffects);
                mods = mods with { AppliedSources = [.. mods.AppliedSources, MapPilfering.AppliedSource] };
            }
        }
        FlushEffects();
        return (mods, auras, newShrineRows);
    }

    /// <summary>Transitions an existing friendly/scripted actor into full hostile combat in place on the same entity id:
    /// applies hostile species/wisp/influence/shrine/aura/map/ailment modifiers once, respects
    /// <c>monster_no_additional_player_scaling</c> for party life scaling, recomputes life, Energy Shield and walk speed,
    /// registers aura-carrier and AI scheduler state, updates <see cref="InstanceWorld.MonsterOrigins"/> and live client
    /// stats/pools, and refreshes the area's remaining-monsters count.</summary>
    public static Task<bool> ActivateHostileMonster(Player player, uint id, SpawnedMonster body,
        IReadOnlyList<MonsterKitSkill>? kit = null, IReadOnlyList<(uint Key, int Value)>? extraStats = null,
        bool clearNpcDialogue = false, bool wakeAndAggro = true) =>
        ActivateHostileMonster(player, id, body, -1, kit, extraStats, clearNpcDialogue, wakeAndAggro);

    public static async Task<bool> ActivateHostileMonster(Player player, uint id, SpawnedMonster body, int auraEffect,
        IReadOnlyList<MonsterKitSkill>? kit = null, IReadOnlyList<(uint Key, int Value)>? extraStats = null,
        bool clearNpcDialogue = false, bool wakeAndAggro = true)
    {
        if (body.Dead || body.Life == 0 || body.Variety is not { } variety) return false;
        double now = AreaTime(player);
        var at = body.Walk.Position(now);
        MonsterModSet? extra = null;
        var (mods, auras, newShrineRows) = PrepareHostileMods(player, variety, body.Level, body.Rarity,
            body.Mods, ref extra, body.PackId, at.X, at.Y, revivedFrom: null, freshMods: true, out long pilferedStolen, auraEffect);
        mods = MonsterModEffects.WithHostileInnateAilmentPenalties(mods);

        int baseLife = Monsters.BaseLife(variety, body.Level) ?? 100;
        int party = mods.Effects[Stat.MonsterNoAdditionalPlayerScaling] != 0
            || HasAppliedSource(mods.AppliedSources, "PartyLife") ? 0 : PartyMonsterLife(player, body.Rarity);
        if (party > 0)
        {
            mods = mods with
            {
                Effects = mods.Effects.Combine(new Dictionary<uint, int> { [Stat.MaximumLifePlusPct] = party }),
                AppliedSources = [.. mods.AppliedSources, "PartyLife"],
            };
        }

        uint oldMaxLife = body.MaxLife;
        uint oldLife = body.Life;
        uint newMaxLife = UnionOfSoulsMaximum(mods.Effects, baseLife, body.Level, 0);
        bool shieldConversion = MonsterEsEnabled && mods.Effects[Stat.MaximumLifePctToConvertToMaximumEnergyShield] > 0;
        if (shieldConversion) newMaxLife = mods.Effects.LifeAfterConversion(newMaxLife);
        uint newLife = oldMaxLife > 0 && oldLife < oldMaxLife
            ? Math.Max(1u, (uint)Math.Min(newMaxLife, Math.Round((double)oldLife * newMaxLife / oldMaxLife)))
            : newMaxLife;
        uint maxEs = ComputeMonsterMaxEnergyShield(variety, body.Level, baseLife, newMaxLife, mods.Effects,
            shieldConversion);
        uint initialEs = maxEs > 0 ? InitialMonsterEnergyShield(mods.Effects, maxEs) : 0;
        double walkSpeed = WithBerserking(body, mods.Effects).MovementSpeed(variety.MovementSpeed)
            * MonsterSpeedRoll.Factor(body.SpeedRoll) * body.Movement.SpeedFactor;

        using (ProjectileMutation(player))
        {
            if (body.Dead || !player.Area.Monsters.TryGetValue(id, out var live) || !ReferenceEquals(live, body))
                return false;
            body.Mods = mods;
            body.RebuildStats();
            body.MaxLife = newMaxLife;
            body.LifeConvertedToShield = shieldConversion;
            body.Life = newLife;
            body.Walk.SetSpeed(walkSpeed, now);
            IReadOnlyList<int>? ownedEffects = kit is { Count: > 0 } ? [.. kit.Select(k => k.Effect)] : null;
            // A mercenary's own kit (supplied or already on the friendly body) was built from raw skill data with only
            // the native skill conversion; scale it once by the final hostile modifier set.
            var nextKit = kit ?? (body.Kit.Count > 0 ? body.Kit : null);
            if (nextKit is { Count: > 0 } && mods.Effects.Ids.Count > 0)
                nextKit = BossKits.ScaleOwnedKit(nextKit, mods.Effects, body.Level);
            body.SetCombatMode(hostile: true, isScripted: false, nextKit: nextKit, ownedEffects: ownedEffects);
            ClearMonsterKitState(body);
            GameHooks.RunMonsterSpawned(player, id, body);
            if (Rosters.TryGetValue(player.Area, out var roster))
            {
                roster.Changed.Add(id);
                roster.IndexMods(id, body);
            }
            if (maxEs > 0) InitMonsterEnergyShield(player.Area, body, maxEs);
            InitMonsterAegisLocked(player, id, body);
            RegisterMonsterAuraCarrier(player.Area, body);
            RegisterForScheduler(player.Area, id, body, now);
            if (wakeAndAggro)
            {
                MonsterBrains.SetAggro(body, true);
                MonsterBrains.Wake(body, now);
            }
            ApplyPackLeaderMinionModsLocked(player.Area, body);
            if (mods.Effects[Stat.NumberOfWispTypesOnMonster] > 0)
                MapWisps.Show(player, id, body);
            if (body.Rarity == MonsterRarity.Unique)
                MapPilfering.TrackBoss(player, id, body, pilferedStolen);
        }

        if (newShrineRows is { Count: > 0 })
            foreach (ushort row in newShrineRows)
                player.Area.Buffs.Set(id, BuffRows.Spec(row, id, null));
        ShowAstralTouched(player, id, mods);
        ShowHybridWidow(player.Area, id, variety);
        if (auras.Rows is { Count: > 0 })
            await MonsterSkills.ShowAuras(player, id, auras.Rows, log: false);

        var statUpdates = new List<(uint Key, int Value)>();
        foreach (var stat in MonsterModClientStats(WithBerserking(body, mods.Effects), newMaxLife, baseLife))
            statUpdates.Add(stat);
        if (maxEs > 0 && !statUpdates.Any(s => s.Key == Stat.MaximumEnergyShield))
            statUpdates.Add((Stat.MaximumEnergyShield, (int)maxEs));
        if (extraStats is not null)
            foreach (var stat in extraStats)
                statUpdates.Add(stat);

        ushort hostileTeam = MapScarabPacks.IsTraitor(variety) ? (ushort)2 : (ushort)1;
        bool teamChanged = true;
        var world = player.Instance.World;
        if (world.MonsterOrigins.TryGetValue(id, out var origin))
        {
            teamChanged = origin.Object.Team != hostileTeam;
            var merged = new Dictionary<uint, int>();
            if (origin.Object.Stats is { } existingStats)
                foreach (var (k, v) in existingStats) merged[k] = v;
            foreach (var (k, v) in statUpdates) merged[k] = v;
            var obj = origin.Object with
            {
                Team = hostileTeam,
                Life = newLife,
                EnergyShield = initialEs,
                Mods = mods.Mods,
                NameWords = mods.NameWords,
                Stats = [.. merged.Select(static p => (p.Key, p.Value))],
            };
            if (clearNpcDialogue)
                obj = obj with { HasDialogue = false, NpcFlags = 0, InteractionFlags = 0 };
            world.MonsterOrigins[id] = origin with { Object = obj };
        }

        // Flip Positioned.Team on live clients (S->C 0x01be) so neutral/friendly teams (e.g. team 70, which is friendly
        // to team 0 in the 3.29 client matrix 0x144494810) become hostile, targetable and hittable by projectiles.
        if (teamChanged)
            await SendWorldRecord(player, id, InstanceProtocol.SetTeam(id, hostileTeam),
                $"0x01be monster 0x{id:x} team {hostileTeam}");
        if (statUpdates.Count > 0) SetStats(player, id, statUpdates);
        if (newLife != oldLife || newMaxLife != oldMaxLife)
            player.Area.Life.Set(id, AreaLife.LifePool, newLife);
        if (maxEs > 0)
            player.Area.Life.Set(id, AreaLife.EnergyShieldPool, initialEs);

        await SendRemainingMonsters(player);
        return true;
    }

    // The area's monsters, once the player is in (Agents/docs/protocol/14-monster-packs.md): MonsterPacks scattered over the
    // walk map, the room points' packs and the unique boss at "mapboss" (AreaPopulation). Towns have none; neither does an
    // area without a walk map. Game_MONSTERS=0 turns it off.
    public static async Task PopulateArea(Player player)
    {
        var layout = player.Layout;
        if (Environment.GetEnvironmentVariable("Game_MONSTERS") == "0" || CaptureTour.Active(CharacterName(player))) return;
        // An entry without a walk map cannot place packs yet. Do not mark the shared instance populated: a later
        // entry with its map ready must still place them. An established save (even empty) needs no new walk map.
        if (player.Instance.Monsters is null && layout.Id != Sirus.Area && layout.Walkable is null) return;
        if (Monsters.Error is { } catalogError)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} area monsters: {catalogError}");
            return;
        }
        // Another player already runs this instance's monsters: this client shows theirs (SharedMonsters.cs).
        if (!ClaimMonsterHost(player)) return;
        // The instance counts as populated only once this pass settles it: a connection that dies or throws while it
        // places the packs must leave them to the next one, which would otherwise keep what was placed so far and never
        // get the area's league encounters.
        void Settled()
        {
            player.Instance.World.Populated = true;
            player.Instance.World.Populating = null;
        }
        // Nothing was placed and nothing may be kept: the next connection places the packs (it has the walk map the
        // catalogue or the level needed, or the error is gone).
        void Abandon() => player.Instance.World.Populating = null;
        // The packs go in one monster at a time, and the overlay's count waits for the last of them (the entry's 0x1a0,
        // Messages.cs): a recount per spawn would be a count of the area per monster.
        using var recount = HoldMonstersRemaining(player);
        // The Crux of Nothingness fight places its three Mystic Fetishes at fixed offsets from the room's mapboss point
        // (KingInMists.cs). Keep that point on the connection so the treant form uses the same origin as the humanoid,
        // and so a kept instance recovers it before its saved monsters are restored.
        player.KingOrigin = null;
        if (layout.Id == "AzmeriLeagueBoss"
            && AreaPopulation.FitRooms(layout.Id, player.Seed, [], "data").Points.FirstOrDefault(p => p.Name == "mapboss") is { } mapboss)
            player.KingOrigin = (mapboss.X, mapboss.Y);
        // A capture tour only waits for the recorder: no monsters to attack the character meanwhile.
        if (CaptureTour.Active(CharacterName(player))) { Settled(); return; }
        // An instance entered before keeps its monsters as the last connection left them: where they were, with their
        // damage; the dead stay dead (#12).
        if (player.Instance.Monsters is { } saved)
        {
            player.MonstersPlaced = true;
            var arrival = player.Walk.Position(AreaTime(player));
            foreach (var s in saved)
                if (Monsters.Find(s.Variety.ToString()) is not { } kept) continue;
                else if (!s.RestoreAtEntry && !s.TerrainBlocked && HeldBackAt(kept, s.Rarity, s.Hostile, (s.X, s.Y), arrival))
                    player.Instance.World.HeldBackMonsters.Add(s);
                else await RestoreMonster(player, kept, s);
            Console.WriteLine($"[gateway] {player.Connection.Remote} area {layout.Id} monsters: {saved.Count} kept from the instance");
            Settled();
            return;
        }
        if (layout.Id == Sirus.Area) { player.MonstersPlaced = true; await Sirus.Populate(player); Settled(); return; }
        // The packs need the walk map; until it exists nothing is placed, so nothing is kept either.
        if (layout.Walkable is not { } walkable) { Abandon(); return; }
        player.MonstersPlaced = true;
        if (MapModsOf(player)?.Get(Stat.MapNukeEverything) > 0) { player.Instance.Monsters = []; Settled(); return; }
        if (Monsters.Error is { } error) { Console.WriteLine($"[gateway] {player.Connection.Remote} area monsters: {error}"); Abandon(); return; }
        var ahead = await PlannedPopulation(player, layout);
        var plan = ahead;
        if (plan is null)
        {
            if (PopulationPacks(player) is not { } area) { Settled(); return; }
            plan = PlanPopulation(player, layout, area);
        }
        string planned = $"planned {(ahead is null ? "on arrival" : "while the client generated the area")} in {plan.Milliseconds:0} ms";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var spawns = plan.Spawns;
        player.LaterFormPoints.Clear();
        foreach (var (row, cell) in plan.LaterForms)
            if (Monsters.Find(row.ToString()) is { } form) player.LaterFormPoints[form.Id] = cell;
        // Recipe arenas have no captured mapboss point: the held last boss forms next to arrival.
        if (MapBossFights.Current.PhaseOf(layout.Id) is { } phase && !player.LaterFormPoints.ContainsKey(phase.Last))
            player.LaterFormPoints[phase.Last] = (layout.SpawnX + 8, layout.SpawnY);
        foreach (var n in plan.Notes) Console.WriteLine($"[gateway] {player.Connection.Remote} area {layout.Id} monsters: {n}");
        int areaLevel = plan.Area.AreaLevel;
        if (MapRunOf(player) is { Area.Level: > 0 } run)
            areaLevel = run.Area.Level;
        else if (LabyrinthDay.LevelOf(layout.Id, player.Seed) is > 0 and var labyrinthLevel)
            areaLevel = labyrinthLevel;
        byte level = (byte)Math.Clamp(areaLevel, 1, 100);
        // Only the ones near the player are created now; the rest are the instance's held-back monsters and are created
        // when a player comes near (HeldBackAt).
        var here = player.Walk.Position(AreaTime(player));
        var admitted = new List<AreaPopulation.Spawn>(spawns.Count);
        foreach (var spawn in spawns)
        {
            if (layout.Id == MavenNucleus.Area && Monsters.Find(spawn.Variety)?.Id == MavenNucleus.Maven)
            {
                await MavenArena.Populate(player, level, (spawn.X, spawn.Y));
                continue;
            }
            if (!await MapEssences.Imprison(player, spawn)) admitted.Add(spawn);
        }
        var pantheon = MapPantheonMods(player, admitted, level);
        var mirrored = MapScarabPacks.MirroredMods(player, admitted, level);
        // Treant Horde: a rare's mods are rolled here, so the pack minions of one that has it are placed as saplings.
        var treant = TreantHordeMods(player, admitted, level, s => mirrored?.GetValueOrDefault(s) ?? pantheon?.GetValueOrDefault(s));
        var tricksterMod = MonsterModRolls.Mods.ById(MapStatMonsters.TricksterMod);
        MonsterModSet? ModsOf(AreaPopulation.Spawn s) => s.AdditionalSource == MapStatMonsters.TricksterSource && tricksterMod is not null
            ? RollRareWithForced(player, Monsters.Find(s.Variety)!,
                UniqueMapFloors.LevelAt(player, level, s.X), AreaRng(player), tricksterMod)
            : mirrored?.GetValueOrDefault(s) ?? pantheon?.GetValueOrDefault(s) ?? treant?.GetValueOrDefault(s);
        MonsterModSet PlannedMods(AreaPopulation.Spawn s)
        {
            var rolled = ModsOf(s);
            var additional = MapScarabPacks.ExtraPackMods(s);
            if (rolled is null) return additional ?? MonsterModSet.None;
            return additional is null ? rolled : rolled with { Effects = rolled.Effects.Plus(additional.Effects) };
        }
        var now = new List<(AreaPopulation.Spawn Spawn, byte Own)>();
        foreach (var s in admitted)
        {
            // Oba's trove raises each room's monsters one level per room after the first;
            // every other area keeps `level`.
            byte own = UniqueMapFloors.LevelAt(player, level, s.X);
            if (HeldBackAt(Monsters.Find(s.Variety)!, s.Rarity, hostile: true, (s.X, s.Y), here))
            {
                player.Instance.World.HeldBackMonsters.Add(new(s.Variety, own, s.Rarity, Hostile: true, s.X, s.Y,
                    Life: uint.MaxValue, Unrisen: true)
                    {
                        Planned = true, PackId = s.PackId, DropsAreaCard = s.DropsAreaCard,
                        Mods = PlannedMods(s),
                    });
                continue;
            }
            now.Add((s, own));
        }
        // A lockstep client's create waits for the frame that carries it (WorldOutput.AwaitBirths): one after another, the
        // packs took a frame each (292 monsters in 9.6 s in The Coast), so they go out together and share frames. Each
        // starts in order, so the ids and rolls are taken in order before its first wait.
        Task<uint> Spawn((AreaPopulation.Spawn Spawn, byte Own) entry) =>
            SpawnPackMonster(entry.Spawn.PackId, player, Monsters.Find(entry.Spawn.Variety)!,
                entry.Own, entry.Spawn.Rarity, entry.Spawn.X, entry.Spawn.Y,
                log: entry.Spawn.Rarity is MonsterRarity.Unique or MonsterRarity.Rare,
                mods: ModsOf(entry.Spawn), extraMods: MapScarabPacks.ExtraPackMods(entry.Spawn),
                alone: false, bulk: true, dropsAreaCard: entry.Spawn.DropsAreaCard, planned: true);
        if (player.Connection.LockstepClient) await Task.WhenAll(now.Select(Spawn).ToList());
        else foreach (var entry in now) await Spawn(entry);
        if (ServerTrace.Latency)
            Console.WriteLine($"[gateway] {player.Connection.Remote} area {layout.Id} entry: {spawns.Count} monsters ({now.Count} created now, {spawns.Count - now.Count} when a player comes near)");
        int extra = 0;
        if (MapRunOf(player) is { ItemRow: > 0 } opening)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in player.Area.Monsters.Values)
                if (m.Variety is { } v) seen.Add(v.Id);
            foreach (string id in MapBossFights.Current.Witnesses(opening.ItemRow))
            {
                if (!seen.Add(id) || Monsters.Find(id) is not { Supported: true } witness || witness.Id != id) continue;
                extra++;
                await SpawnMonster(player, witness, level, MonsterRarity.Unique,
                    layout.SpawnX + extra * 4, layout.SpawnY, log: true, alone: false);
            }
        }
        // The league encounters of a new instance (Rogue Exiles, …): their modules place them now, and the instance keeps
        // them with the packs.
        await GameEvents.RunAreaPopulated(new AreaPopulated(player, level, AreaPopulation.PopulationSeed(layout.Hash, player.Seed),
            [.. spawns.Select(s => (s.X, s.Y))]));
        Console.WriteLine($"[gateway] {player.Connection.Remote} area {layout.Id} monsters: created {spawns.Count + extra} at level {level}, {planned}, " +
            $"placed in {watch.ElapsedMilliseconds} ms: " +
            string.Join(", ", spawns.GroupBy(s => s.Pack).Select(g => $"{g.Key} × {g.Count()}")) +
            (extra > 0 ? $", invitation × {extra}" : "") +
            $"; waiting to rise: {MonsterEmerge.Unrisen(player).Count} ({MonsterEmerge.Buried(player).Count} buried)" +
            $"; unique: {string.Join(", ", spawns.Where(s => s.Rarity == MonsterRarity.Unique).Select(s => $"{Monsters.Find(s.Variety.ToString())!.Name} at ({s.X}, {s.Y})").DefaultIfEmpty("none"))}");
        Settled();
    }

    public static async Task<int> SpawnMavenRing(Player player, IReadOnlyList<string> ids, (int X, int Y) centre, int radius, byte level)
    {
        int n = 0;
        foreach (var (id, x, y) in MavenNucleus.Around(ids, centre, radius))
        {
            if (Monsters.Find(id) is not { Supported: true } extra || extra.Id != id) continue;
            n++;
            await SpawnMonster(player, extra, level, MonsterRarity.Unique, x, y, log: true, alone: false);
        }
        if (n > 0)
            Console.WriteLine($"[gateway] {player.Connection.Remote} Maven fight extras: {n} around ({centre.X}, {centre.Y})");
        return n;
    }

    public sealed class MonsterAiPlan
    {
        // Chases ended this pass: each gets S→C 0x1ac before its give-up Move, as GGG's server sends it (925 of 1166
        // live give-ups). Only a predictive client reads it; a lockstep one ignores 0x1ac (07 §11).
        public readonly List<uint> EndedActions = [];
        public readonly List<(uint Id, SpawnedMonster Monster, int Action, (int X, int Y) From, (int X, int Y) To, string Why)> Moves = [];
        public readonly List<(uint Id, SpawnedMonster Monster, int Action, (int X, int Y) From, (int X, int Y) To)> Chases = [];
        // A far melee chase's leg: a Move to the cell LegCells along the walk-up. Placed by the plan on a predictive client
        // (To is the leg's cell); placed at the gate on a lockstep one, from the player's cell then (To is the plan's).
        public readonly List<(uint Id, SpawnedMonster Monster, int Action, (int X, int Y) From, (int X, int Y) To)> Legs = [];
        // A Move chase (a surround slot's, a negative footprint's), cut to a leg when longer: placed by the plan on a
        // predictive client (To is the leg's cell, or the Move's when it is no longer); placed and cut at the gate on a
        // lockstep one (To is the Move's cell).
        public readonly List<(uint Id, SpawnedMonster Monster, int Action, (int X, int Y) From, (int X, int Y) To)> MoveLegs = [];
        public readonly List<(uint Id, SpawnedMonster Monster, int Action)> Swings = [];
        // Swings a lockstep client's monster began by itself when its chase walk-up got there (no 0x1ab: the client's
        // action is already swinging), with the start of the frame the swing began in.
        public readonly List<(uint Id, SpawnedMonster Monster, int Action, double BegunAt)> ArrivedSwings = [];
        public readonly List<(uint Id, SpawnedMonster Monster, int Action, uint Target, SpawnedMonster Weapon)> WeaponSwings = [];
        public readonly List<(uint Id, SpawnedMonster Monster, int Action, TotemState.Totem Totem)> DecoySwings = [];
        public readonly List<(uint Id, SpawnedMonster Monster)> BossBars = [];
        public readonly List<PlayerMinions.Attack> MinionSwings = [];
        public List<(uint Owner, (int X, int Y) At, double Seconds)>? ArcticTrails;
        internal List<(uint Id, SpawnedMonster Monster, (int X, int Y) From, (int X, int Y) Aim)>? TricksterWalls;
        // What changed on the monsters' chill, freeze and shock (MonsterAilmentChangesLocked), sent before the orders.
        public readonly List<(byte[] Packet, string Log)> Ailments = [];
        internal List<(uint Id, SpawnedMonster Monster, (int X, int Y) At, string Log)>? Knockbacks;
        internal List<(uint Id, SpawnedMonster Monster, (int X, int Y) At, float Seconds, int Generation, string Log)>? Slides;
        // On a lockstep client, the start of the frame the walks were placed in (PlayerWalk.FrameOf at the plan's time).
        public double FrameStart = double.NaN;
    }

    // The connection's own monster AI where its area does not run the game's systems (MonsterAiSystem.cs runs it once a
    // frame for every player otherwise): checked every frame, stepped at the cadence's pace.
    static void StartMonsterAi(Player player, PlayerUpdatesState updates)
    {
        var cadence = new MonsterAiCadence();
        double next = double.NegativeInfinity;
        EveryFrameAsPlayer(player, () => PlayerUpdatesCurrent(player, updates) && player.PendingTransfer is null,
            async player =>
            {
                double now = updates.Schedule.Now(player);
                if (AreaRunsGame(player) || now < next) return;
                await StepMonsterAi(player, cadence);
                next = now + cadence.DelayMilliseconds(updates.Schedule.Now(player)) / 1000.0;
            },
            needsWork: () => !AreaRunsGame(player) && updates.Schedule.Now(player) >= next);
    }

    /// <summary>Pack-wide aggro propagation: when one pack member aggros or takes a hit, nearby living hostile
    /// packmates sharing <see cref="SpawnedMonster.PackId"/> alert immediately and unrisen buried/lurking packmates
    /// schedule a staggered emerge wave. In the area's frame.</summary>
    public static void AlertPackLocked(Player player, SpawnedMonster source, (int X, int Y) origin, double now)
    {
        int packId = source.PackId;
        if (packId <= 0 || !source.Hostile) return;
        int alertRadius = Math.Max(60, source.AggroRange);
        double r2 = (double)alertRadius * alertRadius;
        var lurking = player.Area.EmergeGround.Lurking;
        foreach (var (mateId, mate) in player.Area.MonstersNear(origin, alertRadius + 4))
        {
            if (ReferenceEquals(mate, source) || mate.PackId != packId || !mate.Hostile || mate.Dead || mate.Life == 0
                || mate.Asleep || mate.WorldHidden || mate.EntranceGrace || mate.Scripted)
                continue;
            if (lurking.Contains(mateId)) continue;
            if (mate.Aggro) continue;
            var at = mate.Walk.Position(now);
            double dx = at.X - origin.X, dy = at.Y - origin.Y;
            if (dx * dx + dy * dy > r2) continue;
            // A packmate behind a closed door does not hear the alarm: it would only walk to the door.
            if (DoorSides.Separated(player, player.Walk.Position(now), at)) continue;
            MonsterBrains.SetAggro(mate, true);
            MonsterBrains.SetReturningHome(mate, false, now);
            MonsterBrains.Wake(mate, now);
            mate.LastTarget = null;
            if (mate.Target is null && player.PlayerLife > 0 && !InGracePeriod(player))
                MonsterBrains.SetTarget(mate, player);
        }
        if (MonsterEmerge.SchedulePackEmergeLocked(player, packId, origin, now, excludeId: source.ObjectId))
            WatchBuried(player);
    }

    static bool MonsterImmobile(SpawnedMonster monster) =>
        monster.Variety is { MovementSpeed: 0 } or { Immobile: true };

    static bool CanLeashReturn(Player player, uint id, SpawnedMonster m) =>
        m.Hostile && !m.Fleeing && m.SpawnAnchor != default
        && m.Rarity != MonsterRarity.Unique && !BossKits.IsCampaignBoss(m.Variety)
        && m.Variety is not { BossHealthBar: true }
        && !MonsterImmobile(m)
        && !m.Scripted && !m.Invulnerable && !m.StageRunning && m.LifePhases is null
        && m.OwnerId is null && m.SummonerId is null && !player.Minions.Owns(id) && !m.TemporarilyAllied;

    static (int X, int Y)? FindBackoffCell(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) threat,
        int minDistance, double maxRange)
    {
        double desired = Math.Clamp(minDistance + 10.0, minDistance + 4.0, Math.Max(minDistance + 4.0, maxRange - 4.0));
        double currentDist = Dist(from, threat);
        double step = Math.Max(4.0, desired - currentDist);
        return FindBackoffCell(player, m, from, threat, currentDist, [step, Math.Max(4.0, step * 0.6)]);
    }

    static (int X, int Y)? FindBackoffCell(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) threat,
        double currentDist, ReadOnlySpan<double> distances, IReadOnlyList<ClientPathfinder.Blocker>? bodies = null)
    {
        int size = Math.Max(0, LivingCollision.Size(m));
        double away = from == threat ? AreaRng(player).NextDouble() * Math.Tau
            : Math.Atan2(from.Y - threat.Y, from.X - threat.X);
        // End a Predictive chase with a Move even if boxed in. Prefer a free line, then a free
        // destination. The action end alone leaves the client following its old walk.
        (int X, int Y)? fallback = null, detour = null;
        ReadOnlySpan<double> angles = [0, 0.52, -0.52, 1.05, -1.05, Math.PI / 2, -Math.PI / 2, 2.09, -2.09, 2.62, -2.62, Math.PI];
        if (bodies is null) angles = angles[..5];
        for (int di = 0; di < distances.Length; di++)
        {
            double dist = distances[di];
            for (int i = 0; i < angles.Length; i++)
            {
                double a = away + angles[i];
                int tx = from.X + (int)Math.Round(Math.Cos(a) * dist);
                int ty = from.Y + (int)Math.Round(Math.Sin(a) * dist);
                if (!LockstepTakesMove(from, (tx, ty))) continue;
                if (bodies is null && Dist((tx, ty), threat) <= currentDist + 2) continue;
                if (!player.Layout.WalkableFor(tx, ty, size) || player.Barrier.Contains((tx, ty))) continue;
                bool occupied = bodies is not null && ClientPathfinder.ObjectBlocks(bodies, tx, ty, size + 1, size + 4);
                if (occupied && fallback.HasValue) continue;
                bool clear = true, blocked = occupied;
                foreach (var cell in ClientPathfinder.Line(from, (tx, ty)))
                {
                    if (cell == from || cell == (tx, ty)) continue;
                    if (!m.Walk.Floor(cell.X, cell.Y) || player.Barrier.Contains(cell))
                    { clear = false; break; }
                    if (!blocked && bodies is not null)
                        blocked = ClientPathfinder.ObjectBlocks(bodies, cell.X, cell.Y, size + 1, size + 4);
                }
                if (!clear) continue;
                if (!blocked) return (tx, ty);
                if (!occupied) detour ??= (tx, ty);
                fallback ??= (tx, ty);
            }
        }
        return detour ?? fallback;
    }

    public static MonsterAiPlan PlanMonsterAi(Player player, MonsterAiCadence cadence, double now) =>
        MonsterAiPass.Run(player, cadence, now);

    // On a lockstep client an order whose from cell is not the client's cell puts the client's monster onto it and zeroes
    // its walk's accumulator (0x141e34b40), while the estimate keeps its fraction of the step in progress: the client's
    // next step comes that fraction later than the estimate's, the next order finds the cells apart again as often as
    // not, and the estimate runs a step ahead through runs of orders (live 2026-11-03: two of five orders after such a
    // set found the cells apart, against one of eight after a match; 20 to 26 % of a fight's orders had the estimate a
    // cell ahead). So a monster whose estimate is walking is ordered again only at a frame start right after the
    // estimate's step, where the fraction is under a frame and a client a cell off loses little; the order waits at most
    // two steps past its cadence for such a frame. A standing estimate, and a predictive client, order as ever.
    static bool LockstepReorderDue(Player player, MonsterAiPlan plan, SpawnedMonster m, MonsterAiCadence cadence, double now)
    {
        if (!player.Connection.LockstepClient || double.IsNaN(plan.FrameStart)) return true;
        var (into, step) = m.Walk.StepPhase(plan.FrameStart);
        return step == 0 || into < FrameMs / 1000d + 1e-6 || cadence.ChaseOverdue(m, now, 2 * step, player);
    }

    // An action the client plays where the actor stands, not at the end of a walk-up of its own: it must not be ordered
    // while the actor walks (PlanMonsterAi, "Stand, then act").
    static bool StandsToAct(MonsterAttack a) => a.InPlace || a.Summon is not null;

    // The action generation of an order the plan makes, or of a lockstep give-up or freeze, which sends nothing: any
    // older order still at the gate is dropped. A chase walk-up the client runs (WalkUpOpen) is carried to the new
    // generation, as the client runs it until an order it takes applies (LockstepOrderFrom, at the start of the frame
    // being sent; a Move it refuses leaves its action going on, 0x141949a20), and a give-up or a freeze sends it nothing.
    // A swing order, a flinch, a stage and a transfer move the generation on themselves and close it.
    public static int NextPlannedAction(SpawnedMonster m)
    {
        if (m.ClientChase == m.ActionGeneration) m.ClientChase = m.ActionGeneration + 1;
        return ++m.ActionGeneration;
    }

    // A Move's walk: placed now on a predictive client; on a lockstep client the plan only names the target and the walk
    // is placed when the order goes out (LockstepOrderFrom), so the cell reported here is the walker's cell now.
    static (int X, int Y) PlaceMove(MonsterAiPlan plan, SpawnedMonster m, (int X, int Y) to, double now) =>
        double.IsNaN(plan.FrameStart) ? m.Walk.Order(to.X, to.Y, now) : m.Walk.Position(now);

    // A Move chase's walk, just placed at `at` over the walk saved as `before`, cut to its first LegCells cells when it is
    // longer (07 §5): the walker goes to the leg's cell and is ordered on from there on the chase cadence. Returns the cell
    // to order: the leg's, or the Move's own when the walk is no longer than a leg (or found no way). The leg goes over
    // `before`, as the client gets only the leg: the walk to `to` never ran, and over it a stand's kept time would be spent
    // and the leg start a step late.
    static (int X, int Y) CutToLeg(SpawnedMonster m, (int X, int Y) to, double at, GameServer.Core.World.PlayerWalk.Snapshot before)
    {
        double legSeconds = m.Walk.Speed > 0 ? LegCells / m.Walk.Speed : 0;
        var leg = legSeconds > 0 && m.Walk.ArrivesAt - at > legSeconds + 1e-9 ? m.Walk.Ahead(at, legSeconds) : to;
        if (leg == to || leg == m.Walk.Position(at)) { m.Leg = null; return to; }
        m.Walk.Restore(before);
        m.Walk.Order(leg.X, leg.Y, at);
        m.Leg = leg;
        return leg;
    }

    public static async Task StepMonsterAi(Player player,
        MonsterAiCadence cadence)
    {
        MonsterAiPlan plan;
        await ExpireSummonedMonsters(player);
        if (IsMonsterRunner(player)) TickMercenaryOfferings(player.Area, AreaTime(player));
        MonsterSkills.TickHostileFlameLinks(player);
        await MonsterTrapsTick(player);
        await MonsterMarkersTick(player);
        await HostileGroundsTick(player);
        await PlayerDebuffsTick(player);
        if (player.PlayerLife == 0) await CampaignBossHelpers.OnPlayerDiedInBossArea(player);
        if (IncomingHitTriggersPending(player))
            ReleaseDamageTakenTriggers(player, ProjectilesFor(player));
        // Advance the projectile runtime first: decisions and committed projectile contacts share one game time and pose.
        using (ProjectileMutation(player, phase: "ai")) plan = PlanMonsterAi(player, cadence, Math.Max(ProjectileWorldTime(player), AreaTime(player)));
        await SendMonsterAiPlan(player, cadence, plan);
        if (CurrentGameWork) player.Connection.Performance.MaybeLog(player.Connection.Remote);
    }

    /// <summary>The orders of an AI pass (its moves, chases and legs), each as the record it writes when its turn comes:
    /// on a lockstep client the walk is placed then, at the start of the frame being sent (LockstepOrderFrom).</summary>
    public static List<(uint Id, SpawnedMonster M, int Action, Func<byte[]?> Packet, string? Log)> MonsterAiOrders(Player player, MonsterAiPlan plan) =>
        MonsterOrderPresenter.Orders(player, plan, MonsterIntents.FromPlan(plan));

    sealed record OrdinaryTotemSwingTarget(int Action, TotemState.Totem Totem);
    static readonly RuleTable<SpawnedMonster, OrdinaryTotemSwingTarget> OrdinaryTotemSwings = new();

    static bool MonsterCanTargetOrdinaryTotem(SpawnedMonster monster) =>
        monster.Hostile && monster.Attack is
        {
            Summon: null,
            Damage.IsZero: false,
            Ranged: false,
            Projectile: null,
            Spell: false,
            Trap: null,
            Storm: null,
            Strike: null,
            Use: null,
            ComboSteps: null,
            NoContact: false,
            IsDischarge: false,
        };

    static bool HasActiveOrdinaryTotemSwing(SpawnedMonster monster) =>
        OrdinaryTotemSwings.TryGetValue(monster, out var target) && target.Action == monster.ActionGeneration;

    static void ClearOrdinaryTotemSwing(SpawnedMonster monster, int action)
    {
        if (OrdinaryTotemSwings.TryGetValue(monster, out var target) && target.Action == action)
            OrdinaryTotemSwings.Remove(monster);
    }

    static double ClosestLivingTotemDistanceLocked(Player owner, (int X, int Y) from, double now)
    {
        var totems = owner.Totems.All;
        double best = double.PositiveInfinity;
        for (int i = 0; i < totems.Count; i++)
        {
            var totem = totems[i];
            if (!totem.Alive(now)) continue;
            double td = Dist(from, totem.At);
            if (td < best) best = td;
        }
        return best;
    }

    // Hostile melee monsters can target a living player totem when it is strictly closer than the player (and the
    // monster is not taunted by the player or a Decoy Totem). Uses indexed All traversal (zero allocations),
    // MonsterSurround via decoyChasers for chase slots, and DecoyTotem.RunTotemSwing for swing execution.
    static bool PlanOrdinaryTotemTarget(Player player, MonsterAiCadence cadence, MonsterAiPlan plan, uint id,
        SpawnedMonster monster, double now, (int X, int Y) from, double playerDistance, bool still,
        ref List<(MonsterSurround.Asker Asker, SpawnedMonster M, TotemState.Totem Totem)>? chasers)
    {
        var totems = player.Totems.All;
        if (totems.Count == 0 || !MonsterCanTargetOrdinaryTotem(monster) || monster.Attack is not { } attack)
            return false;
        TotemState.Totem? best = null;
        double bestDist = playerDistance;
        for (int i = 0; i < totems.Count; i++)
        {
            var totem = totems[i];
            if (!totem.Alive(now)) continue;
            double td = Dist(from, totem.At);
            if (td < bestDist) { bestDist = td; best = totem; }
        }
        if (best is null) return false;
        double reach = attack.Range + best.BodySize;
        if (bestDist <= reach)
        {
            if (StandsToAct(attack) && monster.Walk.Moving(now)) return true;
            if (!BossKits.Ready(monster, attack, now)
                || (monster.Kit.Count == 0 && !MonsterAiCadence.Due(now, monster.CooldownReadyAt)))
                return true;
            monster.LastTarget = null;
            monster.ClientChase = null;
            monster.ClientChaseAttack = null;
            monster.ClientSwingAt = null;
            monster.SwingGeneration = ++monster.ActionGeneration;
            monster.BusyUntil = now + attack.Seconds;
            BossKits.Consume(monster, attack, now);
            cadence.BeginSwing(monster, monster.ActionGeneration);
            OrdinaryTotemSwings.AddOrUpdate(monster, new(monster.ActionGeneration, best));
            plan.Swings.Add((id, monster, monster.ActionGeneration));
            return true;
        }
        if (!still)
        {
            (chasers ??= []).Add((new(id, from.X, from.Y, LivingCollision.Size(monster), monster.LastTarget, reach, false),
                monster, best));
            return true;
        }
        return false;
    }

    public static async Task RunPlannedMonsterSwing(Player player, MonsterAiCadence cadence, uint id, SpawnedMonster m, int action, double? begunAt = null)
    {
        bool handedOff = false;
        try
        {
            if (OrdinaryTotemSwings.TryGetValue(m, out var totemTarget) && totemTarget.Action == action)
            {
                await RunTotemSwing(player, id, m, action, totemTarget.Totem, requireDecoyTaunt: false, label: "totem");
                return;
            }
            handedOff = await MonsterSwingCore(player, id, m, action, cadence: cadence, begunAt: begunAt);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        // Anything else is a server bug: the swing was already shown, so name the lost hit instead of faulting the task
        // unobserved (review 2026-10-30).
        catch (Exception ex) { Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} swing {action} failed: {ServerLog.Describe(ex)}"); }
        finally
        {
            ClearOrdinaryTotemSwing(m, action);
            if (!handedOff) cadence.CompleteSwing(m, action);
        }
    }

    // A monster swings at the player: its skill as an action aimed at the player (0x1ab, flags | 0x80 + target id; a melee
    // swing with its own rising sequence and the 0x1ac that starts it), then at the contact point (the clip's keyframe,
    // half the attack time without rig data; a projectile skill's clip contact, MonsterRelease) the hit lands if the monster still lives and the player is still in reach (walking away dodges
    // it): the player's life goes down by the monster's damage (0x1b1 on the player). At 0 the client runs the player's
    // death.
    // PoE's evasion entropy (wiki: Evasion): shared by every attack against the player, reset after 3.33 s. Call under
    // the area's frame.
    public static bool EvadesLocked(Player player, int hitChance, double now)
    {
        if (player.EvasionEntropy < 0 || now - player.LastEvasionAt > 3.33)
            player.EvasionEntropy = player.IncomingHitRandom.Next(100);
        player.LastEvasionAt = now;
        player.EvasionEntropy += hitChance;
        if (player.EvasionEntropy < 100) return true;
        player.EvasionEntropy -= 100;
        return false;
    }

    // Ordinary AI work belongs to this monster object in this connection. Generations also prevent a flinch that has
    // already ended from reviving an old queued order or contact. Callers may already hold Monsters.
    public static bool MonsterActionCurrent(Player player, uint id, SpawnedMonster m, int action)
    {
        if (!MonsterPresent(player, id, m) || player.PlayerLife == 0 || m.StageRunning || m.ActionGeneration != action
            || StagedAttack.HeldGeneral(m)
            || !(m.Hostile || KingInMists.IsFetish(m.Variety) || player.Minions.Owns(id, m))) return false;
        double now = AreaTime(player);
        // A freeze can land after the last planning pass but before a queued release in the same frame.
        if (m.SwingGeneration == action && m.Attack is { InPlace: true } && !m.Ailments.Idle
            && MonsterActionFactor(m, now) == 0) return false;
        return now >= m.FlinchUntil && !MonsterArcticArmourActive(m, now) && MonsterSummonMayAct(player, m, now);
    }

    /// <summary>When a monster's projectile skill releases its shot, as a delay from the start of its action
    /// 0x1ab: its measured launch frame when it has one (MonsterAttack.LaunchFrames), scaled by any runtime action-speed
    /// change (chill/haste) and clamped strictly inside the action duration so accelerated monsters never overrun
    /// <c>BusyUntil</c> and drop their shot; every skill without a row keeps the clip contact's fraction of the attack
    /// time. Read from the attack built once per skill, never per hit.</summary>
    public static double MonsterLaunchDelay(MonsterAttack attack, double contact, double seconds)
    {
        if (attack.LaunchFrames is not int frames) return seconds * contact;
        double frameSeconds = Program.FrameMs / 1000d;
        double scale = attack.Seconds > 0 && seconds > 0 ? seconds / attack.Seconds : 1;
        double delay = Math.Max(0, frames) * frameSeconds * scale;
        return seconds > 0 ? Math.Min(delay, Math.Max(0, seconds - frameSeconds)) : delay;
    }

    public static bool MonsterPresent(Player player, uint id, SpawnedMonster m)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired || player.PendingTransfer is not null
            || m.Dead || m.Life == 0 || m.Binding is not { } binding || binding.Id != id) return false;
        var area = player.Area;
        return ReferenceEquals(binding.Area, area) && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m);
    }

    // Apply the stage effect and end recovery on the area game clock, at the actual send gate. Hot-reloaded
    // workers resume the same deadlines and one-shot state; a pause cannot consume the remaining stage time.
    public static async Task CompleteMonsterStage(Player player, uint id, SpawnedMonster m)
    {
        while (true)
        {
            if (!MonsterPresent(player, id, m) || !m.StageRunning) return;
            bool completed = false;
            await SendWorldRecords(player, id, () =>
            {
                var bytes = AdvanceMonsterStageRecords(player, id, m, AreaTime(player));
                completed = !m.StageRunning;
                if (bytes is not null)
                    Console.WriteLine($"[gateway] {player.Connection.Remote} => monster 0x{id:x} ({m.Label}) stage " +
                        $"{(completed ? "complete" : "effect")}: life {m.Life}, game time {AreaTime(player):0.000}");
                return bytes;
            });
            if (completed) return;
            int wait;
            double next = m.StageEffectApplied ? m.BusyUntil : m.StageEffectAt;
            wait = player.Paused ? 100 : (int)Math.Clamp(Math.Ceiling((next - AreaTime(player)) * 1000), 16, 1000);
            await AreaWait(PlayerUpdateRole.MonsterAction, wait);
        }
    }

    // Called only at the send gate; all one-shot state changes and their packets belong to the same guarded update.
    public static byte[]? AdvanceMonsterStage(Player player, uint id, SpawnedMonster m, double now) =>
        AdvanceMonsterStageRecords(player, id, m, now) is { } records ? [.. records.SelectMany(r => r)] : null;

    public static byte[][]? AdvanceMonsterStageRecords(Player player, uint id, SpawnedMonster m, double now)
    {
        if (!MonsterPresent(player, id, m) || !m.StageRunning || player.Paused) return null;
        var stage = m.Stage!;
        // A stage started by an older loaded module retains its recovery deadline.
        if (double.IsNaN(m.StageEffectAt))
            m.StageEffectAt = m.BusyUntil - stage.CastSeconds + stage.EffectSeconds(m.Variety is { } variety
                ? SkillsFor(player).MonsterContact(variety.Id, "Throw", 0xffff) : null);
        var bytes = new List<byte[]>();
        if (!m.StageEffectApplied && now >= m.StageEffectAt)
        {
            if (m.Variety?.ComponentsOrBase.ToList().IndexOf("Transitionable") is int t and >= 0)
                bytes.Add(InstanceEntities.TransitionableUpdate(id, (byte)t, stage.TransitionTo));
            m.Life = m.MaxLife;
            m.StageEffectApplied = true;
        }
        if (!m.Busy(now))
        {
            bytes.Add(InstanceProtocol.ActionEnded(id));
            m.StageRunning = false;
            CampaignBossHelpers.SetInvulnerable(player, id, m, false, BossForms.CannotBeDamagedBuff);
        }
        return bytes.Count > 0 ? bytes.ToArray() : null;
    }

    // Recheck at the actual encryption/send gate: movement, a swing echo or its contact may have waited behind a hit
    // reaction. Paused work keeps its original generation and resumes only while that generation still exists.
    // A lockstep client applies an order at the start of the frame its 0x1ab goes out in, so a lockstep order's walk is
    // placed here, in the send gate under conn.Monsters: at the start of the frame being sent (the frame advances in
    // the frame end's own gate, so an order written after a 0x2b7 sees the new frame), after the steps the walk the
    // client is still running takes in the frames before it (StepWalkers), from the cell they leave the walker on,
    // which the order reports.
    // Placed by the plan instead, a walk whose 0x1ab a frame end overtook (the AI pass and the frame loop are separate
    // tasks: 14 of 1 193 chase orders in a traced fight, live 2026-11-03) started a frame early on the server, and the
    // overtaken frame was replayed with the new walk where the client still ran the old one. A predictive client's walk
    // is the plan's.
    // The chase walk-up the order replaces stays open through those frames (NextPlannedAction), testing its goal as the
    // client's does. When it began its swing there, or the AI has since taken that swing, the order would only wait
    // behind the swing (0x141e937b0), so nothing is sent and the AI takes the swing on its next pass.
    // A melee chase leg placed at a lockstep frame's start `at`: the walk-up to the player's cell then, cut to its leg.
    // Returns the walker's cell, the cell to order and whether to send the attack aimed at the player instead: an
    // estimate that finds no way keeps the attack order, as the planner does without frames (the client's own search
    // may find one; a Move to its own cell would leave it standing).
    public static ((int X, int Y) Here, (int X, int Y) Aim, bool Attack) PlaceLockstepLeg(Player player, SpawnedMonster m, int action, double at)
    {
        var playerAt = player.Walk.Position(at);
        var before = m.Walk.Save();
        var walk = m.Walk.Approach(playerAt.X, playerAt.Y, m.Attack!.Range - 1, at, LivingCollision.PlayerSize);
        var leg = m.Walk.Ahead(at, LegCells / m.Walk.Speed);
        // A leg within two cells is no way either: the client would not take it (LockstepTakesMove), and the attack's
        // walk-up is the one the estimate just placed.
        if (!LockstepTakesMove(walk.Here, leg))
        {
            TakeLockstepChase(m, action, walk.Here, playerAt, at);
            return (walk.Here, playerAt, true);
        }
        // The client gets only the leg, so it goes over the walk before the walk-up, which never ran: over the walk-up a
        // stand's kept time would be spent and the leg start a step late. The leg ends any walk-up the client ran.
        m.Walk.Restore(before);
        m.ClientChase = null;
        return (m.Walk.Order(leg.X, leg.Y, at), leg, false);
    }

    // A chase order at the send gate: the attack aimed at the player, from the cell its walk-up starts on, or null when
    // the walk-up it replaces began its swing first (LockstepOrderFrom).
    public static byte[]? ChaseAtGate(Player player, MonsterAiPlan plan, uint id, SpawnedMonster m, int action,
        (int X, int Y) from, (int X, int Y) to)
    {
        // Placed at the gate, the chase aims at the player's cell at that frame's start, as the plan would have.
        var aim = to;
        if (LockstepOrderFrom(player, plan, id, m, action, from, at =>
        {
            var (here, playerAt) = PlaceLockstepChase(player, m, action, at);
            aim = playerAt;
            return here;
        }) is not { } start) return null;
        return InstanceProtocol.ActionStarted(id, start.X, start.Y, aim.X, aim.Y, m.Attack!.SkillId, m.NextSequence(), 0, targetObjectId: player.Id);
    }

    // A melee chase order (the attack aimed at the player) placed at a lockstep frame's start `at`: the walk-up to the
    // player's cell then, as the order starts at the frame's start, before any object ticks (a monster in a hit's recovery
    // is ordered only from the frame after it: TakeHitPacket). Returns the walker's cell and the player's.
    public static ((int X, int Y) Here, (int X, int Y) Aim) PlaceLockstepChase(Player player, SpawnedMonster m, int action, double at)
    {
        var playerAt = player.Walk.Position(at);
        var here = m.Walk.Approach(playerAt.X, playerAt.Y, m.Attack!.Range - 1, at, LivingCollision.PlayerSize).Here;
        TakeLockstepChase(m, action, here, playerAt, at);
        return (here, playerAt);
    }

    // A chase order whose walk-up was just placed at `at` from `here`, as the client takes it. Its MoveTo tests the goal
    // where the monster stands first (0x141e81c20 → 0x141e81950): met, the swing starts in the order's own frame
    // (0x141e82310 → 0x141e9afc0, no 0x1ac in lockstep), for the AI to take (PlanMonsterAi). A search that finds no path
    // ends the action (0x141e82010 → 0x141e82310). Otherwise the walk-up is open, and the step pass tests its goal every
    // frame (StepFrames), with the search timer the setup's search zeroed (0x141e82010) counting from this frame.
    static void TakeLockstepChase(SpawnedMonster m, int action, (int X, int Y) here, (int X, int Y) player, double at)
    {
        m.LastTarget = player;
        m.ClientChase = null;
        m.ClientChaseTimerFrom = at;
        m.ClientChaseAttack = m.Attack;
        if (m.Walk.InReachOf(here, player, (int)(m.Attack!.Range - 1), LivingCollision.PlayerSize))
            (m.ClientSwingAt, m.ClientSwingAction) = (at, action);
        else if (m.Walk.Reached && !m.Walk.ReachedGoal)
        {
            m.LastTarget = null;
            m.NextChaseRetryAt = at + MonsterAiCadence.RetrySeconds;
        }
        else m.ClientChase = action;
    }

    // A Move chase (a surround slot) placed at a lockstep frame's start `at` and cut to its leg. Returns the walker's
    // cell, the cell to order and whether to send it: a Move the client would not take is not sent, and the walk the
    // estimate had goes on, as the client's action does (any walk-up too); one it takes ends that action.
    public static ((int X, int Y) Here, (int X, int Y) Aim, bool Taken) PlaceLockstepMoveLeg(SpawnedMonster m, (int X, int Y) to, double at)
    {
        var here = m.Walk.Position(at);
        var (saved, leg) = (m.Walk.Save(), m.Leg);
        var placed = m.Walk.Order(to.X, to.Y, at);
        var aim = CutToLeg(m, to, at, saved);
        if (LockstepTakesMove(here, aim))
        {
            m.ClientChase = null;
            return (placed, aim, true);
        }
        m.Walk.Restore(saved);
        m.Leg = leg;
        return (here, aim, false);
    }

    // A plan Move (a flight, a minion's or a Rampage chase; a give-up or a freeze's stop on a predictive client) at the
    // send gate: its 0x1ab, or null when a lockstep client would not take it (LockstepTakesMove, 07 §6). On a lockstep
    // client the walk is placed at the start of the frame being sent (LockstepOrderFrom); a Move it would not take is not
    // sent and the estimate keeps its walk, as the client's action goes on (any walk-up too); one it takes ends that
    // action.
    public static byte[]? PlanMoveAtGate(Player player, MonsterAiPlan plan, uint id, SpawnedMonster m, int action,
        (int X, int Y) from, (int X, int Y) to, string why)
    {
        const ushort Move = 0x2909;
        bool taken = true;
        if (LockstepOrderFrom(player, plan, id, m, action, from, at =>
        {
            var here = m.Walk.Position(at);
            taken = LockstepTakesMove(here, to);
            if (!taken) return here;
            m.ClientChase = null;
            return m.Walk.Order(to.X, to.Y, at);
        }) is not { } start) return null;
        if (!taken)
        {
            if (ServerTrace.Ai) Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) {why}: Move to {to} within 2 cells of {start}: not sent, its walk goes on to {m.Walk.Destination}");
            return null;
        }
        return InstanceProtocol.ActionStarted(id, start.X, start.Y, to.X, to.Y, Move, NextMonsterMoveSequence(player, m), player.MonsterOrderFlags);
    }

    // The actor installs each order's sequence on its action (0x14219aa10); its hit lookup matches that sequence
    // on the same actor (0x141e977f0). Lockstep Moves and chases share the actor's rising order counter.
    // Called only after admission, in the area's frame, so a refused Move consumes no sequence.
    internal static ushort NextMonsterMoveSequence(Player player, SpawnedMonster m) =>
        player.Connection.LockstepClient ? m.NextSequence() : player.NextActionSequence();

    // A lockstep client takes a Move order only when its target is 3 or more cells from the walker's cell. The test is
    // the admission of Move and MoveSpecial (vtable slot +0x130, 0x141949a20): dx*dx + dy*dy >= 9 from the walker's own
    // cell to the target, which 0x141e94900 runs before it ends the current action and before 0x141e95080 sets the
    // pair; the order's pair plays no part. A refused Move is destroyed there: no position set, no search, and the
    // current action goes on. MoveForced (0x3f1f) has no such test. The client sums the squares in 32-bit ints and
    // reads the sum as unsigned (0x1400f0c90), so this does too, wrapping as the client's does; within an area's cells
    // it is Chebyshev 3 or more.
    // Live 2026-11-04, monster Moves applied under trace-lockstep-tick.js with the path search hooked: 317 of 317 within
    // 2 cells untouched, 8 244 of 8 244 farther ones searched, set when the from cell differed. The player's Moves
    // follow the same rule (07 §6).
    public static bool LockstepTakesMove((int X, int Y) here, (int X, int Y) aim)
    {
        unchecked
        {
            int dx = aim.X - here.X, dy = aim.Y - here.Y;
            return (uint)(dx * dx + dy * dy) >= 9;
        }
    }

    static (int X, int Y)? LockstepOrderFrom(Player player, MonsterAiPlan plan, uint id, SpawnedMonster m, int action,
        (int X, int Y) from, Func<double, (int X, int Y)> place)
    {
        if (double.IsNaN(plan.FrameStart) || player.Connection.LockstepFrame is not { } frame) return from;
        // Out of this client's wake zone since the plan: its copy has stopped ticking (the 0x1aa went out first), so an
        // order would walk the estimate alone until it is back. Nothing is sent and nothing placed (KeepWakeZone).
        if (MonsterAsleep(player, id)) return null;
        StepWalkers(player, frame.Start);
        if (m.ClientSwingAt is not null && m.ClientSwingAction == action || m.SwingGeneration == action)
        {
            if (ServerTrace.Ai) Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) order {action} not sent: its walk-up began its swing"
                + $"{(m.ClientSwingAt is { } at ? $" at {at:0.000}" : "")} before the frame from {frame.Start:0.000}");
            return null;
        }
        m.ClientActionWalkStop = null;   // the order replaces the action whose end would have stopped the walk
        return place(frame.Start);
    }

    // When an order written now in its send gate (under conn.Monsters) starts on the client. A lockstep client starts it at
    // the start of the frame its 0x1ab goes out in, before any object ticks (07 §6), so an in-place attack is dated there
    // (its contact and BusyUntil follow) and placed there, after the steps of the frames before it, as a walk is
    // (LockstepOrderFrom). Those steps are usually replayed already (the plan's pass and the frame pass after each 0x2b7
    // step the walkers to the frame's start); a gate that runs between a 0x2b7 and that frame pass still has the frame
    // before it to replay, where a step the client found blocked would otherwise leave the from cell a step ahead.
    public static double LockstepOrderStart(Player player, double now)
    {
        if (!player.Connection.LockstepClient || player.Connection.LockstepFrame is not { } frame) return now;
        StepWalkers(player, frame.Start);
        return Math.Min(now, frame.Start);
    }

    /// <summary>Sends every movement/chase order of an AI pass. On lockstep/area-frame clients, batches all ready
    /// monster orders into a single SendWorldBatch under one shared MonsterBlockerFrame so BlockerBuild runs once per
    /// pass instead of once per monster (saving ~1,000 blocker builds/sec under 1,000-monster crowds).</summary>
    public static async Task SendMonsterAiOrders(Player player, MonsterAiPlan plan)
    {
        if (plan.Moves.Count == 0 && plan.Chases.Count == 0 && plan.Legs.Count == 0 && plan.MoveLegs.Count == 0) return;
        var orders = MonsterAiOrders(player, plan);
        if (orders.Count == 0) return;
        if (!player.Connection.LockstepClient && !InAreaFrame(player))
        {
            foreach (var (id, m, action, packet, log) in orders)
                await SendMonsterAction(player, id, m, action, packet, log);
            return;
        }
        var ready = new List<(uint Id, SpawnedMonster M, int Action, Func<byte[]?> Packet, string? Log, WorldObject Target)>(orders.Count);
        List<(uint Id, SpawnedMonster M, int Action, Func<byte[]?> Packet, string? Log)>? unborn = null;
        foreach (var order in orders)
        {
            if (!MonsterActionCurrent(player, order.Id, order.M, order.Action)) continue;
            var target = player.Connection.WorldOutput.PublishedObject(order.Id);
            if (target.IsReady) ready.Add((order.Id, order.M, order.Action, order.Packet, order.Log, target));
            else (unborn ??= []).Add(order);
        }
        if (ready.Count > 0)
        {
            WorldObject[] targets = new WorldObject[ready.Count];
            for (int i = 0; i < ready.Count; i++) targets[i] = ready[i].Target;
            while (CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0)
            {
                bool checkedAtGate = false;
                await SendWorldBatch(player, targets, _ =>
                {
                    using (ProjectileMutation(player, phase: "send"))
                    {
                        if (player.Paused) return null;
                        checkedAtGate = true;
                        double gateAt = player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame
                            ? frame.Start : AreaTime(player);
                        AreaWalkState? sendWalks = player.Area.Driven && player.Instance is { } sendInstance
                            && AreaWalks.TryGetValue(sendInstance.World, out var foundWalks) ? foundWalks : null;
                        double steppedBefore = sendWalks?.SteppedTo ?? double.NaN;
                        if (player.Connection.LockstepClient && player.Connection.LockstepFrame is not null)
                            StepWalkers(player, gateAt);
                        bool walked = sendWalks is not null
                            && (double.IsNaN(steppedBefore) ? !double.IsNaN(sendWalks.SteppedTo) : sendWalks.SteppedTo != steppedBefore);
                        var sendSample = sendWalks is not null && !walked
                            && sendWalks.Sample.Frame == player.Area.Frame
                            && sendWalks.Sample.Version == player.Area.MonstersVersion
                            && sendWalks.Sample.MotionRevision == player.Area.MonsterMotionRevision
                            && sendWalks.Sample.DeadRevision == player.Area.DeadMonstersRevision ? sendWalks.Sample : null;
                        using var blockers = player.BeginPlanningBlockers(gateAt, sendSample?.Revision, sendSample?.Changing);
                        List<OutputRecord>? records = null;
                        for (int i = 0; i < ready.Count; i++)
                        {
                            var (id, m, action, packet, log, target) = ready[i];
                            if (!MonsterActionCurrent(player, id, m, action)) continue;
                            if (packet() is { Length: > 0 } bytes)
                                (records ??= new List<OutputRecord>(ready.Count)).Add(PresentedRecord(target, bytes, log));
                        }
                        return records is { Count: > 0 } ? new OutputBatch(records.ToArray()) : null;
                    }
                });
                if (checkedAtGate) break;
                await AreaWait(PlayerUpdateRole.MonsterAction, 16);
            }
        }
        if (unborn is not null)
            foreach (var (id, m, action, packet, log) in unborn)
                await SendMonsterAction(player, id, m, action, packet, log);
    }

    // The record belongs to the acting monster unless the caller names another published object: a Rampage weapon's
    // hit answers with the weapon's own life (RampageIncoming), and the action's generation still gates that answer.
    public static async Task<bool> SendMonsterAction(Player player, uint id, SpawnedMonster m, int action, Func<byte[]?> packet, string? log = null,
        uint? recordId = null)
    {
        uint record = recordId ?? id;
        while (MonsterActionCurrent(player, id, m, action))
        {
            bool checkedAtGate = false, sent = false;
            await SendWorldRecord(player, record, [], log, atGate: () =>
            {
                // The projectile runtime first, as in the AI pass: a lockstep order places its walk here, and a contact
                // still pending before that would read the new walk's cells as the old walk's.
                using (ProjectileMutation(player, phase: "send"))
                {
                    if (!MonsterActionCurrent(player, id, m, action) || player.Paused) return null;
                    checkedAtGate = true;
                    var bytes = packet();
                    sent = bytes is not null;
                    // Everyone in the area sees it, with the frame's delta (SharedMonsters.cs).
                    return bytes;
                }
            });
            if (checkedAtGate) return sent;
            await AreaWait(PlayerUpdateRole.MonsterAction, 16);
        }
        return false;
    }

    internal const int MonsterActionRecheckMs = 100;

    public static async Task<bool> WaitMonsterActionTime(Player player, uint id, SpawnedMonster m, int action, double until)
    {
        if (!CurrentGameWork || !double.IsFinite(until)) return false;
        // Waits for the time itself, looking again at most every MonsterActionRecheckMs (a cancelled action is let go
        // then), instead of every 16 ms: each attacking monster's wait took the area lock 60 times a second, and in a pack
        // fight these waits were the lock's largest user (CPU profile 2026-11-18: 3.7 s of lock waits in 25 s).
        while (true)
        {
            int wait;
            if (!MonsterActionCurrent(player, id, m, action)) return false;
            double left = until - AreaTime(player);
            if (!player.Paused && left <= 0) return true;
            wait = player.Paused ? MonsterActionRecheckMs : (int)Math.Clamp(Math.Ceiling(left * 1000), 1, MonsterActionRecheckMs);
            await AreaWait(PlayerUpdateRole.MonsterAction, wait);
        }
    }

    // Only an admitted ordinary melee swing with complete clock metadata uses this progress clock. The area clock
    // stops during a pause; generations and the same presence/recovery checks as other contacts cancel stale work.
    public static async Task<bool> WaitMonsterMeleeContact(Player player, uint id, SpawnedMonster m, int action)
    {
        if (!CurrentGameWork) return false;
        while (true)
        {
            if (!MonsterActionCurrent(player, id, m, action)
                || m.MeleeClock is not { } clock || clock.Generation != action) return false;
            if (!player.Paused && clock.Clock.Elapsed(AreaTime(player)) >= clock.Contact) return true;
            await AreaWait(PlayerUpdateRole.MonsterAction, 16);
        }
    }

    // Melee is Animation.dat category 1 (its column 2 is false), so Actor.slow_animations_go_to_idle controls the
    // native clamp. Unknown resource composition or clip metadata retains the existing fraction-based schedule.
    // Round the pre-action-speed period as MonsterAttack.Stats does: native animation setup reads those integer ms.
    public static double? MonsterMeleeContactSeconds(SkillCatalog.MonsterClipContact? clip, bool? slowAnimationsGoToIdle,
        double attackSeconds) => clip is { ClockMetadataAvailable: true, ContactMs: { } contact }
            && slowAnimationsGoToIdle is { } idle
        ? AnimationEventClock.Seconds(clip.LengthMs, contact, Math.Round(attackSeconds * 1000) / 1000,
            idle, clip.SlowBeginMs, clip.SlowEndMs, clip.BudgetSeconds)
        : null;

    public static bool BeginMonsterMeleeClockLocked(Player player, SpawnedMonster m, int action, ushort sequence,
        double startedAt, double now)
    {
        if (m.ActionGeneration != action || m.SwingGeneration != action) return false;
        m.MeleeClock = null;
        if (m.Attack is not { InPlace: false, Release: null, Projectile: null, Summon: null, DualWielding: false } attack
            || !string.IsNullOrEmpty(attack.AnimationKey)
            || m.Variety is not { } variety)
            return false;
        var catalog = SkillsFor(player);
        // Special melee skills and kit-owned/custom skill ids can select other animation categories. Only the
        // native Melee action is established here; off-hand selection likewise needs its own clip metadata.
        if (catalog.ActionName(attack.SkillId) != "Melee") return false;
        double period = MonsterSwingSeconds(player, m, now);
        var clip = catalog.MeleeClock(variety.Id, sequence);
        // Replace the variety's base attack duration with this clip's base duration. Keep the speed modifiers
        // already included in period; virtual action speed is applied separately by the clock below.
        if (clip is { LengthMs: > 0 } && variety.AttackMs > 0 && !attack.Scripted && attack.Effect is int effect
            && NativeMonsterStat(NativeMonsterSkillStats(catalog, effect, m.Level), Stat.ActionAttackOrCastTimeUsesAnimationLength) != 0)
            period *= clip.LengthMs / (double)variety.AttackMs;
        if (MonsterMeleeContactSeconds(clip, variety.SlowAnimationsGoToIdle, period)
            is not { } contact) return false;
        // Native body +0x1f8 changes when virtual_action_speed_+% is published, independently of the clip's raw
        // speed. Use the same rounded stat, rather than folding an unrounded action factor into the clip duration.
        var clock = new ActionTimeClock(startedAt, Math.Max(0, 1 + m.Ailments.SentActionSpeed / 100d));
        double duration = Math.Round(period * 1000) / 1000;
        m.MeleeClock = (action, clock, contact, duration, player.LockstepActionTail);
        m.BusyUntil = clock.Deadline(duration) + player.LockstepActionTail;
        return true;
    }

    // Called when the AI queues an action-speed stat, as its walk retiming is; the packet is sent by the ensuing
    // dispatch. Freeze keeps its existing AI cancellation/contact suppression path, without a -100 speed stat.
    public static void RetimeMonsterMeleeClockLocked(SpawnedMonster m, double now, int actionSpeedPercent)
    {
        if (m.MeleeClock is not { } clock || clock.Generation != m.ActionGeneration || m.SwingGeneration != clock.Generation) return;
        bool recovering = clock.Clock.Elapsed(now) < clock.Duration;
        clock.Clock.SetRate(now, Math.Max(0, 1 + actionSpeedPercent / 100d));
        if (recovering) m.BusyUntil = clock.Clock.Deadline(clock.Duration) + clock.Tail;
    }

    // Commit the flinch with native Actor TakeHit recovery, which cancels the current walk/attack and blocks new
    // actions. ActionEnded or a rig-only AnimationUpdate leaves Positioned's movement advancing underneath the clip.
    // If the send gate was busy, recovery starts when sent; a pause does not consume that recovery time.
    public static async Task SendMonsterFlinch(Player player, uint id, SpawnedMonster m, StunHit stun, bool log)
    {
        while (true)
        {
            double threshold = HitReaction.Threshold(m);
            if (m.Invulnerable || m.CannotBeStunned || m.Effects.CannotBeStunned || HitReaction.Chance(stun, threshold) <= 0) return;
            if (m.Life == 0 || m.Dead || m.HitAnimations is not { Count: > 0 })
            {
                if (CurrentGameWork && !player.Closed && !player.LeavingArea && !player.RageRetired
                    && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), m))
                    HitReaction.TryFlinch(m, stun, AreaTime(player), AreaRng(player));
                return;
            }
            if (!MonsterPresent(player, id, m)) return;
            bool checkedAtGate = false;
            await SendWorldRecord(player, id, [], null, atGate: () =>
            {
                // A hit already landed. Publish its recovery on the frozen clock so its input handler can finish.
                if (!MonsterPresent(player, id, m)) return null;
                checkedAtGate = true;
                double now = AreaTime(player);
                if (!HitReaction.TryFlinch(m, stun, now, AreaRng(player))) return null;
                float seconds = (float)(m.FlinchUntil - now);
                if (log) Console.WriteLine($"[gateway] {player.Connection.Remote} => 0x01d1 monster 0x{id:x} TakeHit recovery {seconds:0.000} s, " +
                    $"action {m.ActionGeneration}, recovery until {m.FlinchUntil:0.000}");
                // Animation.dat row 5 selects TakeHit through this actor's native ACT. Keep clip selection and
                // completion with Actor recovery instead of following it with a rig-only 0x1b2 override.
                return TakeHitPacket(player, id, m, m.FlinchUntil, now);
            });
            if (checkedAtGate) return;
            await AreaWait(PlayerUpdateRole.MonsterAction, 16);
        }
    }

    // A monster's 0x1d1 TakeHit for the recovery from `now` until `until` (its FlinchUntil when that is still the hit's),
    // written in its send gate (under conn.Monsters): every hit's and a Rampage stun's (RampageStunPacket). On a lockstep
    // client that recovery runs in the client's frames from the frame being sent, so FlinchUntil becomes the end of the
    // frame it ends in (LockstepRecoveryEnds), and the AI orders the monster from the next frame on, where an order starts
    // at the frame's start as any other does. An order sent in the end frame itself would start in the monster's own
    // tick, after the player's: its chase would test his cell after his step there, which the server knows only once that
    // frame is complete (a body that blocks the step, or an order of his placed later in the frame, changes it). The cost
    // is one frame's stand after the recovery; the frame GGG orders in after a TakeHit is not traced.
    // A walker on frames is stopped here, in the frame the client gets the 0x1d1 in, not where the hit was committed
    // (HitReaction.TryFlinch): a projectile's output goes out after its commit, often a frame later, and the client walks
    // until then.
    sealed class PublishedFlinchState
    {
        public int Generation = -1;
        public double Until = double.NegativeInfinity;
    }
    static readonly RuleTable<SpawnedMonster, PublishedFlinchState> PublishedFlinchGenerations = new();

    static int PublishedFlinchGeneration(SpawnedMonster monster) =>
        PublishedFlinchGenerations.TryGetValue(monster, out var state) ? state.Generation : -1;

    static double PublishedFlinchUntil(SpawnedMonster monster) =>
        PublishedFlinchGenerations.TryGetValue(monster, out var state) ? state.Until : double.NegativeInfinity;

    // A Lockstep stun may be presented after a Predictive runner took over the path.
    static void StopForTakeHit(SpawnedMonster m, double now)
    {
        if (m.Walk.OnFrames(now) || MonsterSkills.InterruptedTravel(m)) InterruptMonsterWalk(m, now);
    }

    public static byte[] TakeHitPacket(Player player, uint id, SpawnedMonster m, double until, double now)
    {
        float seconds = (float)(until - now);
        StopForTakeHit(m, now);
        double publishedUntil = until;
        if (player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame && m.FlinchUntil == until)
            m.FlinchUntil = publishedUntil = LockstepRecoveryEnds(frame, seconds);
        var published = PublishedFlinchGenerations.GetOrCreateValue(m);
        published.Generation = m.ActionGeneration;
        published.Until = Math.Max(published.Until, publishedUntil);
        return InstanceProtocol.ActorAnimation(id, seconds, PlayerHitRecovery.TakeHitAnimation);
    }

    // The end of the frame in whose tick a lockstep client ends a monster's TakeHit recovery of `seconds`, its 0x1d1
    // written in `frame`. Meanwhile the monster starts nothing: the 0x1d1's handler (0x141e9c700) sets Actor +0x219 & 2,
    // the action gate (0x141e941a0) refuses every start while it is set, and an order that comes meanwhile waits in the
    // Actor (0x141e937b0 keeps it at +0x1c0). The monster's own tick counts each frame's time (33 ms as float seconds)
    // against the duration, through Actor +0x26c (0x141e957f0) or the end of the clip fit to the duration (0x141e99c50),
    // and in the frame that uses it up 0x141e99d50 clears the mask and starts the waiting order (0x141e94900). The
    // 0x1d1's own frame does not count: bench 2026-11-05, a 1.0 s recovery ended 31 frames after it (orders sent 30
    // frames after it were seen still waiting after their own frame's step, none of 114 sent 31 after). Not traced: the
    // rate the countdown multiplies the frame's time by (+0x1a0's +0x1f8; a chill may slow it) and a TakeHit the
    // client refuses (0x141e9c700 returns early during some actions), for which the AI waits all the same.
    public static double LockstepRecoveryEnds((double Start, double End) frame, float seconds) =>
        LockstepCountdownFrames(seconds) is { } frames ? frame.Start + (frames + 1) * (frame.End - frame.Start) : double.PositiveInfinity;

    // How many frames' time (33 ms as float seconds each) uses up a duration the client counts down in its ticks; null
    // for a count the frame's time no longer changes (an infinite or huge duration), which never ends on the client.
    public static int? LockstepCountdownFrames(float seconds)
    {
        float left = seconds, length = FrameMs / 1000f;
        int frames = 0;
        for (; left > 0; frames++)
        {
            if (left - length == left) return null;
            left -= length;
        }
        return frames;
    }

    // "Gain X% of Missing Unreserved Life before being Hit by an Enemy" (PoB CalcDefence: only while alive, capped at the
    // recoverable unreserved Life). A blocked hit still counts:
    // blocking does not prevent the defender's when-hit effects (wiki Blocking). Call in the area's frame.
    public static void GainLifeBeforeEnemyHitLocked(Player player, IReadOnlyDictionary<uint, int> stats) =>
        GainLifeBeforeEnemyHitLocked(player, stats, AreaTime(player));

    static void GainLifeBeforeEnemyHitLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        uint lifeCap = LifeCap(player);
        if (player.PlayerLife == 0 || player.PlayerLife >= lifeCap) return;
        int defiance = CurrentDefiance(player, now);
        long pct = stats.GetValueOrDefault(Stat.MissingUnreservedLifePctGainedAsLifeBeforeHit);
        if (defiance > 0) pct += (long)stats.GetValueOrDefault(Stat.MissingUnreservedLifePctGainedAsLifeBeforeHitPerDefiance) * defiance;
        if (pct <= 0) return;
        if (LifeRecovery.NonLeechBlocked(name => stats.GetValueOrDefault(name))) return;
        var leech = LeechOf(player);
        uint before = player.PlayerLife;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife,
            (lifeCap - player.PlayerLife) * (double)pct / 100.0, ref leech.LifeInstantCarry, minimum: 1);
        if (ServerTrace.Combat && defiance > 0)
            Console.WriteLine($"[gateway] {player.Character.Name} gains {pct}% of missing Life before an enemy hit "
                + $"({defiance} Defiance): life {before} -> {player.PlayerLife}/{lifeCap}");
    }

    static void GainManaBeforeEnemyHitLocked(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        int pct = stats.GetValueOrDefault(Stat.MissingUnreservedManaPctGainedAsManaBeforeHit);
        if (pct <= 0 || player.PlayerLife == 0 || stats.GetValueOrDefault(Stat.NoManaRecovery) != 0
            || ManaRecoveryBlocked(player, ProjectileWorldTime(player))) return;
        uint cap = (uint)UnreservedMana(player);
        if (player.PlayerMana >= cap) return;
        var leech = LeechOf(player);
        player.PlayerMana = RecoveryPool.Advance(player.PlayerMana, cap,
            (cap - player.PlayerMana) * (double)pct / 100, ref leech.ManaInstantCarry);
    }

    // The sequence a predictive swing's 0x1ab carries: the walk-up takes the monster's next sequence, and so does
    // an in-place action. Until now the in-place one kept the 0xffff placeholder, leaving the client with no current
    // action for the matching 0x1af (one access violation in StartChannelling from reusing 0xffff, recorded in
    // ClientState.cs). An explicit sequence a caller passed is kept; a lockstep order takes its sequence from
    // MonsterSwingOrderLocked instead.
    public static ushort MonsterSwingSequence(Player player, SpawnedMonster m, bool walkUp, ushort sequence) =>
        !player.Connection.LockstepClient && (walkUp || sequence == MonsterActionSequence) ? m.NextSequence() : sequence;

    // A swing order written in its send gate at `now` (under conn.Monsters): when it starts (LockstepOrderStart), its
    // attack time, the monster's and the player's cells there, and the monster's state from it; null when the monster
    // cannot act. A generic swing's action speed is read at `now`, not at the order's start: a freeze or chill sent
    // earlier in the frame reaches the client before the order applies.
    public static (double StartedAt, double Seconds, (int X, int Y) From, (int X, int Y) Player, ushort Sequence)? MonsterSwingOrderLocked(
        Player player, SpawnedMonster m, MonsterAttack a, int action, bool generic, double seconds, double now,
        ushort sequence = MonsterActionSequence)
    {
        double startedAt = LockstepOrderStart(player, now);
        if (generic)
        {
            double acceptedFactor = MonsterActionFactor(m, now);
            if (acceptedFactor <= 0) return null;
            seconds = MonsterSwingSeconds(player, m, now) / acceptedFactor;
        }
        else
        {
            seconds = MonsterBuffedSkillSeconds(m, a, seconds);
            if (!a.Spell && a.Summon is null)
                seconds /= ProtectorAttackSpeedFactor(player, m, now);
        }
        EndMercenaryWitheringStep(player.Area, m, now);
        if (a.Effect == MercenaryDivineRetribution)
        {
            if (!BossKits.Ready(m, a, startedAt)) return null;
            MercenaryRetributionWindows.Remove(m);
            BossKits.Consume(m, a, startedAt);
        }
        m.MeleeClock = null;
        int uses = a.Effect == MercenaryDivineIreEffect ? DivineIreMaxStages
            : a.Effect == BoarBanditReaveEffect ? 1 + BoarReaveRepeats(SkillsFor(player), m.Level)
            : 1 + AreaSpellRepeats(player, m, a) + (a.Effect is int repeated && (a.Projectile is not null || ShouldUseOrdinaryMonsterProjectileFlight(a))
                ? BossMoves.ShotRepeats(SkillsFor(player), repeated, m.Level) : 0);
        uses = a.Effect switch
        {
            MercenaryFlameblastEffect => MercenaryFlameblastStages(player, m),
            MercenaryBlightEffect => MercenaryBlightPulses,
            MercenaryChargedDash => MercenaryChargedDashTicks + 1,
            MercenaryShockNovaEffect => 1 + MercenaryShockNovaRepeats(player, m.Level),
            _ => uses,
        };
        m.BusyUntil = startedAt + uses * seconds + player.LockstepActionTail;
        if (a.Summon is { } summoning && m.Kit.Count == 0) m.SummonReadyAt = startedAt + summoning.CooldownSeconds;
        if (a.CooldownSeconds > 0 && m.Kit.Count == 0) m.CooldownReadyAt = startedAt + a.CooldownSeconds;
        m.SwingGeneration = action;
        m.SwingOrderedAt = startedAt;
        m.StunImmuneSwing = a.CannotBeStunnedDuringAction ? action : null;
        m.KnockbackImmuneSwing = a.CannotBeKnockedBackDuringAction ? action : null;
        m.UndyingSwing = a.CannotDieDuringAction ? action : null;
        // An in-place action does not touch a lockstep client's walker: a walk under way goes on under it. The Actor
        // stops that walk when it ends the action, with the stop that waits for the tick, so the walk ends with the
        // next frame's steps. The action's own frame counts toward its time here (unlike a hit's recovery): a 0.99 s
        // attack ordered in frame n was ended in n + 30 and its walk stood from n + 31 (tick trace 2026-11-10, two of
        // two; only that duration is traced).
        m.ClientActionWalkStop = player.Connection.LockstepClient && (!generic || a.InPlace) && m.Walk.Moving(startedAt)
            && LockstepCountdownFrames((float)seconds) is { } frames ? startedAt + uses * frames * (FrameMs / 1000d) : null;
        // The accepted action owns the sequence that its later hit must name (0x14219aa10, 0x141e977f0).
        // Assign it after admission and carry it with the order, including through a projectile's flight.
        if (player.Connection.LockstepClient && a.Summon is not { KeepsAttack: false }) sequence = m.NextSequence();
        return (startedAt, seconds, m.Walk.Position(startedAt), player.Walk.Position(startedAt), sequence);
    }

    public static Task MonsterSwing(Player player, uint id,
        SpawnedMonster m, int action, MonsterAttack? use = null, bool area = false, double areaRadius = 0, ushort? sequence = null,
        double? begunAt = null) =>
        MonsterSwingCore(player, id, m, action, use, area, areaRadius, sequence, begunAt, cadence: null);

    internal static async Task<bool> MonsterSwingCore(Player player, uint id,
        SpawnedMonster m, int action, MonsterAttack? use = null, bool area = false, double areaRadius = 0, ushort? sequence = null,
        double? begunAt = null, MonsterAiCadence? cadence = null)
    {
        if ((use ?? m.Attack) is not { } a) return false;
        if (StagedAttack.HeldGeneral(m) || MonsterCandidateCues.IsPayloadOnly(m.Variety, a.Effect)) return false;
        if (a is { Effect: MonsterNativeCombatCues.HillockSlam or MonsterNativeCombatCues.BoulderThrow
                    or MonsterNativeCombatCues.BoulderSlam, Release: null } && m.Variety is { } nativeVariety)
            a = MonsterNativeCombatCues.ConfigureAttack(nativeVariety, a.Effect!.Value, a);
        // Entry protection: a protected player is not attacked (the planner also skips hostile monsters meanwhile).
        if (!CurrentGameWork || InGracePeriod(player)) return false;
        // A monster's lightning skill used inside its own storm cloud's range charges it.
        if (a.Effect is int lightningEffect && player.ProjectileRuntime is { Active: true } orbSession
            && orbSession.HasHostileStormOrb(id))
            orbSession.HostileStormOrbOnLightningUse(id, m, lightningEffect);
        // A kit skill that is more than a hit: a travel, a buff on itself, a curse (MonsterSkills).
        // Not a swing the client's walk-up began: that one is the chase's melee clip, whatever the kit chose since.
        if (a.Use is { } skill && !area && begunAt is null)
        {
            await MonsterSkills.Play(player, id, m, action, a, skill);
            return false;
        }
        // A walk-up swing is the chase's melee clip: it hits as the kit's plain attack, not as the skill chosen since.
        if (begunAt is not null && a.Use is not null && m.Kit.Count > 0) a = m.Kit[0].Attack;
        a = MonsterFrenzyAttackDamage(m, a);
        if (NamharimAttacks.IsAmbush(m.Variety, a.Effect))
        {
            await NamharimAttacks.Ambush(player, id, m, a, action);
            return false;
        }
        // A swing the client's own chase action began when its walk-up got there (a lockstep client, PlanMonsterAi): no
        // order goes out, the clip is the chase order's, and the contact counts from the start of the frame it began in.
        if (begunAt is { } begun && use is null && !area)
        {
            double begunSeconds;
            ushort begunSeq;
            bool nativeClock;
            if (!MonsterActionCurrent(player, id, m, action)) return false;
            double factor = MonsterActionFactor(m, begun);
            if (factor == 0) return false;
            begunSeconds = MonsterSwingSeconds(player, m, begun) / factor;
            begunSeq = m.Sequence;
            if (a.Effect is VaalGargantuanWildStrike or MercenaryWildStrikeEffect or VaalFallenElementalHit) a = MonsterAttackForSequence(player, m, a, begunSeq);
            if (m.Variety?.Row == 6207 && a.Effect == 5940)
            {
                await DoubleSlash(player, id, m, a, action, begun, begunSeconds, player.Walk.Position(begun), begunSeq);
                return false;
            }
            if (IsHostilePerforate(a.Effect))
            {
                var aim = player.Walk.Position(begun);
                double contact = ReleaseOrCustomContact(a, CustomAnimationContact(player, m, a, begunSeq))
                    ?? (string.IsNullOrEmpty(a.AnimationKey) ? StanceContact(player, m, a, begunSeq) : null) ?? 0.5;
                if (await WaitMonsterActionTime(player, id, m, action, begun + MonsterLaunchDelay(a, contact, begunSeconds)))
                    ReleaseHostilePerforate(player, id, m, a, action, aim, begunSeq);
                return false;
            }
            if (a.Effect == MercenaryDoubleStrike)
            {
                await RunMercenaryDoubleStrike(player, id, m, a, action, begunSeq, begun, begunSeconds);
                return false;
            }
            if (a.Effect == AbyssVendigoComboAttack)
            {
                await RunAbyssVendigoCombo(player, id, m, a, action, begunSeq, begun, begunSeconds);
                return false;
            }
            if (a.Effect == MercenaryHolySweep)
            {
                var aim = player.Walk.Position(begun);
                double contact = StanceContact(player, m, a, begunSeq) ?? 0.5;
                if (await WaitMonsterActionTime(player, id, m, action, begun + begunSeconds * contact))
                    await ReleaseMercenaryHolySweep(player, id, m, a, action, begunSeq, aim);
                return false;
            }
            nativeClock = BeginMonsterMeleeClockLocked(player, m, action, begunSeq, begun, begun);
            if (ServerTrace.Ai) Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({m.Label}) swings at the player from its walk-up, begun {AreaTime(player) - begun:0.000} s ago, attack time {begunSeconds:0.00} s");
            var strikeAim = a.Effect == ExileLightningStrikeEffect ? player.Walk.Position(begun) : ((int X, int Y)?)null;
            double? begunCustomAnimContact = CustomAnimationContact(player, m, a, begunSeq);
            // A weapon-stanced monster's swing lands on its stance clip's contact, ahead of the native melee clock.
            double? begunStance = a.Release is null && string.IsNullOrEmpty(a.AnimationKey) ? StanceContact(player, m, a, begunSeq, "Melee") : null;
            ushort? begunType = a.Effect is int begunEffect ? SkillsFor(player).ActionHash(begunEffect) : null;
            bool areaContact = begunType is IceCrashUse.Action or VaalGroundSlamAction or VaalGlacialHammerAction;
            var aimAtStart = areaContact ? (a.AreaAtSelf ? m.Walk : player.Walk).Position(begun) : default;
            if (AreaSetup.Runs(player) && !areaContact && a.Effect != MercenarySmite)
            {
                bool useClock = nativeClock && begunStance is null && begunCustomAnimContact is null;
                double contactAt = useClock ? 0 : begun + begunSeconds * (ReleaseOrCustomContact(a, begunCustomAnimContact) ?? begunStance
                    ?? (string.IsNullOrEmpty(a.AnimationKey) && m.Variety is { } v ? SkillsFor(player).MonsterContact(v.Id, "Melee", begunSeq)?.ContactFraction : null) ?? 0.5);
                QueueMonsterMeleeContact(player, cadence, id, m, action, begunSeq, a, useClock, contactAt, strikeAim);
                return true;
            }
            if (nativeClock && begunStance is null && begunCustomAnimContact is null)
            {
                if (!await WaitMonsterMeleeContact(player, id, m, action)) return false;
            }
            else
            {
                double begunContact = ReleaseOrCustomContact(a, begunCustomAnimContact) ?? begunStance
                    ?? (string.IsNullOrEmpty(a.AnimationKey) && m.Variety is { } v ? SkillsFor(player).MonsterContact(v.Id, "Melee", begunSeq)?.ContactFraction : null) ?? 0.5;
                if (!await WaitMonsterActionTime(player, id, m, action, begun + begunSeconds * begunContact)) return false;
            }
            if (areaContact)
                await MonsterSlamOrHammerContact(player, id, m, a, action, begunType, aimAtStart, begunSeq);
            else
                await MonsterContact(player, id, m, action, begunSeq, a, hammerAim: null, strikeAim: strikeAim);
            return false;
        }
        // Its attack time now: a chill slows it by its action speed, Soul of Gruthkul's upgrade by the player's attacker slow.
        // A King skill carries its own cast time. Predictive keeps its existing sequence selection;
        // lockstep assigns the actor's sequence when the send gate admits the action below.
        double seconds;
        ushort seq;
        if (use is null && !area)
        {
            double factor = MonsterActionFactor(m, ProjectileWorldTime(player));
            if (factor == 0) return false;
            seconds = MonsterSwingSeconds(player, m, ProjectileWorldTime(player)) / factor;
            seq = sequence ?? MonsterActionSequence;
        }
        else
        {
            seconds = a.Seconds;
            seq = sequence ?? player.NextActionSequence();
        }
        double startedAt = 0;
        double contactDelay = 0;
        bool meleeClock = false;
        const int KosisBeamEffect = 11012;
        bool kosisBeam = a.Effect == KosisBeamEffect && !a.NoContact;
        bool totemChannel = a.Proxy && !a.NoContact
            && a.Effect is (MercenaryScorchingRayTotemEffect or MercenaryWitherTotemEffect);
        double kosisBeamEnd = 0;
        (int X, int Y)? projectileAim = null;
        (int X, int Y) stormAim = default;
        (int X, int Y) areaAim = default;
        (int X, int Y)? summonAim = null;
        (int X, int Y) beamOrigin = default, beamAim = default;
        bool sharedContact = (m.Variety?.Row, a.Effect) is (6869, IncursionSummonPipe)
            or (>= 6962 and <= 6964, IncursionPipeSpark) or (6588, 1688) or (7969, 1856) or (10665, FungoidArtillery)
            or (9290, ExpeditionOrb or ExpeditionEgg) or (9276, ExpeditionSnipe) or (7780, 8890) or (7783, 8891)
            or (1092, PoporoLightningOrbs) or (4316, 4800) or (4184, 4802 or 4803)
            || IsOrdinaryRollingMagma(m.Variety, a.Effect)
            || a.Effect is HayoxiGrenade or IncursionWaterVortex or ArchitectTotems
            || a.Summon is { Variety: 3274 or 3275 } || DefiledExtractorSawblade.Handles(m.Variety, a.Effect);
        uint? arcMinion = null;
        bool viperSnakes = a.Effect == BossSummons.ViperSnakes && m.Variety?.Row == 7816;
        bool hillockSlam = a.Effect == MonsterNativeCombatCues.HillockSlam && MonsterNativeCombatCues.IsHillock(m.Variety);
        bool wheelAttack = MonsterNativeCombatCues.UsesBoulder(m.Variety, a.Effect);
        bool walkUp = use is null && !area && !a.InPlace;
        // The send gate can change the duration for action speed or a temporary buff.
        // The packet label is evaluated before the order is admitted.
        bool trace = ServerTrace.Combat || ServerTrace.Ai;
        double requestedSeconds = seconds;
        byte? resolvedSummonAnim = null;
        bool summonFallbackOrientation = false;
        if (a.Summon is { KeepsAttack: false } && !viperSnakes)
        {
            byte anim = a.Effect switch
            {
                BossSummons.DwellerSummonEffect => DwellerSummonAnimation,
                // Atziri.act (monster_contacts profile 602) has no SpellAreaOfEffect.
                // Her two summon actions have no GrantedEffects.Animation of their own.
                3401 or 3402 => 23, // SpellBuff: mirror_image
                3386 => 73,         // Cyclone: beckoning_channel
                int effect when SkillCatalog.EffectAnimationRow(effect) is >= 0 and <= byte.MaxValue and int row => (byte)row,
                _ => SummonAnimation,
            };
            resolvedSummonAnim = m.Variety is { } variety
                ? ResolveMonsterSummonAnimation(SkillsFor(player), variety.Id, anim)
                : anim;
            summonFallbackOrientation = resolvedSummonAnim is null;
        }
        if (!await SendMonsterAction(player, id, m, action, () =>
        {
            double now = AreaTime(player);
            var parasiteTree = a.Effect == ParasiteTreeSummonEffect ? ParasiteTreeFor(player, m.Walk.Position(now), a.Range) : null;
            if (a.Effect == ParasiteTreeSummonEffect && parasiteTree is null) return null;
            if (MonsterSwingOrderLocked(player, m, a, action, use is null && !area, seconds, now, seq) is not { } order) return null;
            (startedAt, seconds, seq) = (order.StartedAt, order.Seconds, order.Sequence);
            var (from, playerAt) = (order.From, order.Player);
            if (a.Effect == MercenaryBurrow)
            {
                var landing = MovementLanding(player, MercenaryBurrow, from, playerAt);
                playerAt = player.Layout.WalkableFor(landing.X, landing.Y, LivingCollision.Size(m)) ? landing : from;
            }
            (beamOrigin, beamAim) = (from, playerAt);
            summonAim = parasiteTree ?? playerAt;
            // The client-drawn straight mortar and ordinary ranged attacks retain the action order's aim throughout
            // windup (141ba7c30 -> 141b6c630). Reacquiring here at release would turn a dodged shot toward the player.
            if (sharedContact || a.Effect == MercenaryFireballImpact || IsMercenaryArrowClone(a.Effect) || RetainsMonsterProjectileAim(SkillsFor(player), a))
                projectileAim = playerAt;
            // A storm is aimed where the player stood when the cast began; its falls scatter around that cell.
            if (a.Storm is not null) stormAim = a.AreaAtSelf ? from : playerAt;
            // An area skill lands where its action aims (a nova around its user), wherever the player goes meanwhile.
            areaAim = a.AreaAtSelf ? from : playerAt;
            seq = MonsterSwingSequence(player, m, walkUp, seq);
            a = MonsterAttackForSequence(player, m, a, seq);
            if (kosisBeam)
            {
                var stats = GolemData.Skill(SkillsFor(player), KosisBeamEffect, m.Level).Stats;
                kosisBeamEnd = startedAt + Math.Max(seconds, stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d);
                m.BusyUntil = kosisBeamEnd + player.LockstepActionTail;
                SetKosisBeam(m, action, seq);
                RefillMonsterEnergyShieldLocked(player.Area, id, m);
            }
            if (m.Variety?.Row == 8681 && a.Effect is 534 or 540)
                a = a with { KnockbackDirection = GroundSlamWave.Direction(from, playerAt) };
            if (totemChannel && double.IsFinite(m.ExpiresAt)) m.BusyUntil = m.ExpiresAt + player.LockstepActionTail;
            if (walkUp) meleeClock = BeginMonsterMeleeClockLocked(player, m, action, seq, startedAt, now);
            // A summoning skill's action (ActionTypes SummonSpecificMonstersInFront) plays nothing on the client (live
            // 2026-11-01: the Immolator stayed shut): its actor's clip is played instead (0x1d1). Prefer the skill's
            // own GrantedEffects.Animation row (e.g. 23 SpellBuff on SSMExpeditionVolatileZombie) over SummonAnimation (22).
            if (a.Summon is { KeepsAttack: false })
            {
                // The impact owns the animation. Viper has no SpellAreaOfEffect on her rig.
                if (viperSnakes)
                {
                    if (player.Connection.LockstepClient) seq = m.NextSequence();
                    return InstanceProtocol.Orientation(id, MathF.Atan2(playerAt.X - from.X, from.Y - playerAt.Y));
                }
                if (resolvedSummonAnim is not byte playAnim)
                {
                    if (player.Connection.LockstepClient) seq = m.NextSequence();
                    return InstanceProtocol.Orientation(id, MathF.Atan2(playerAt.X - from.X, from.Y - playerAt.Y));
                }
                return InstanceProtocol.ActorAnimation(id, (float)seconds, playAnim);
            }
            bool scytheDash = m.Variety?.Row == 9299 && a.Effect == ExpeditionScytheDash;
            bool karuiDash = KaruiDashSlam.Handles(m.Variety, a.Effect);
            if (karuiDash) beamAim = KaruiDashSlam.Landing(player, m, from, playerAt);
            bool namharimProwl = NamharimAttacks.IsProwl(m.Variety, a.Effect);
            if (namharimProwl) beamAim = NamharimAttacks.ProwlEnd(player, m, from, playerAt);
            if (namharimProwl && from != beamAim)
            {
                m.ClientActionWalkStop = null;
                m.Walk.Slide(beamAim.X, beamAim.Y, seconds, startedAt);
            }
            bool janaarDash = JanaarAttacks.IsDash(m.Variety, a.Effect);
            if (janaarDash) beamAim = ArenaHazards.Landing(player, m, from,
                ArenaHazards.Toward(from, playerAt, Math.Min(60, ArenaHazards.Distance(from, playerAt))));
            bool pitLeap = UsesPitPrimordialLeap(m.Variety, a.Effect);
            if (pitLeap) beamAim = PitPrimordialLanding(player, m, from, playerAt);
            bool groundAim = karuiDash || pitLeap || namharimProwl || janaarDash || LioneyeDelayedBarrage.Handles(m.Variety, a.Effect);
            var aim = groundAim ? beamAim : a.AreaAtSelf ? from : playerAt;
            uint? aimedObject = groundAim || a.Effect == MercenaryBurrow || BetrayalVines.Handles(m.Variety, a.Effect) ? null : a.AreaAtSelf ? id : player.Id;
            if (scytheDash)
            {
                aim = beamAim = ExpeditionScytheLanding(player, m, from, playerAt);
                aimedObject = null;
            }
            byte[]? stopTeleport = null;
            if (!area && a.ArcMinionVarietyHash != 0)
            {
                arcMinion = player.Area.MonstersNear(from, a.Range)
                    .Where(entry => IsArcMinion(entry.Value, id, a.ArcMinionVarietyHash))
                    .Select(entry => (Id: (uint?)entry.Key, Distance: Dist(entry.Value.Walk.Position(startedAt), from)))
                    .Where(entry => entry.Distance <= a.Range)
                    .OrderBy(entry => entry.Distance).ThenBy(entry => entry.Id).Select(entry => entry.Id).FirstOrDefault();
                if (arcMinion is uint target && player.Area.Monsters.TryGetValue(target, out var minion))
                {
                    aimedObject = target;
                    aim = minion.Walk.Position(startedAt);
                }
            }
            if (a.StationaryAttack)
            {
                bool wasMoving = m.Walk.Moving(now) || m.Walk.Moving(startedAt)
                    || m.Walk.Destination != from || m.ClientActionWalkStop is not null;
                m.Walk.Cancel(now);
                m.Walk.Teleport(from.X, from.Y, now);
                m.ClientActionWalkStop = null;
                if (wasMoving)
                    stopTeleport = MonsterPositionCorrection(id, m, from);
            }
            if (wheelAttack && a.Effect == MonsterNativeCombatCues.BoulderThrow) projectileAim = playerAt;
            byte[] actionBytes;
            // Casticus's throw action can leave the client standing through the next chase. Play the
            // same clip that times the server projectile without starting a second action on the client.
            if (a.Effect == BossKits.BloodwingShieldThrow && m.Variety is { } bloodwingBoss
                && a.Projectile?.AnimationKey is { } throwKey
                && SkillsFor(player).MonsterContact(bloodwingBoss.Id, throwKey, seq) is { LengthMs: > 0 } shield)
                actionBytes = MonsterNativeCombatCues.StartRigClip(id, shield.Index,
                    (float)(shield.LengthMs / (seconds * 1000)), from, aim);
            else if (hillockSlam)
                actionBytes = MonsterNativeCombatCues.StartAnimation(id, seconds, MonsterNativeCombatCues.HillockSlamAnimation, from, aim);
            else if (a.ComboSteps is { Count: > 0 } && MonsterCandidateCues.IsDisgustVomit(m.Variety, a.Effect))
                actionBytes = MonsterNativeCombatCues.StartAnimation(id, seconds, MonsterCandidateCues.DisgustVomitAnimation, from, aim);
            else if (string.IsNullOrEmpty(a.AnimationKey) && m.Variety is { } variety && MonsterCandidateCues.ForAttack(SkillsFor(player), variety, a, seq) is { } cue)
            {
                if (a.Projectile is null)
                    a = a with { Release = new(cue.Clip.Animation, cue.Clip.ContactFraction!.Value, null, false), AreaHitsAllPlayers = true };
                else
                    projectileAim = aim;
                actionBytes = MonsterNativeCombatCues.StartAnimation(id, seconds, cue.Animation, from, aim);
            }
            else if (a.Projectile is { Variation: 0 } && MonsterNativeCombatCues.IsPurifierSpray(m.Variety, a.Effect))
            {
                // This rig clip is in the unarmed stance only. The server owns the spray's flight.
                projectileAim = aim;
                actionBytes = MonsterNativeCombatCues.StartRigClip(id, 43, (float)(2.0 / seconds), from, aim);
            }
            else if (wheelAttack && player.Instance?.World.MonsterOrigins.TryGetValue(id, out var original) == true
                && original.Object.ActorStance != MonsterNativeCombatCues.BoulderStance)
                actionBytes = MonsterNativeCombatCues.StartRigClip(id, a.Effect == MonsterNativeCombatCues.BoulderThrow ? 8u : 1u,
                    (float)(MonsterNativeCombatCues.WheelClipSeconds / seconds), from, aim);
            else
            {
                actionBytes = walkUp ? InstanceProtocol.ActionStartedNow(id, from.X, from.Y, aim.X, aim.Y, a.SkillId, seq, 0, aimedObject ?? 0)
                    : InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y, a.SkillId, seq, player.MonsterOrderFlags, targetObjectId: aimedObject);
                if (!walkUp && player.Layout.Id == MavenNucleus.Area)
                    MavenArena.Of(player)?.RememberCast(m, action, player.Area.Frame, seconds, a.SkillId, seq, aim, aimedObject);
            }
            if (wheelAttack && MonsterStateMachine.TrySet(player, id, m, MonsterNativeCombatCues.BoulderState, 1, out var boulderState)
                && boulderState is not null) actionBytes = [.. boulderState, .. actionBytes];
            return stopTeleport is null ? actionBytes : [.. stopTeleport, .. actionBytes];
        }, trace
            ? (viperSnakes ? $"0x01b9 monster 0x{id:x} ({m.Label}) aims LegionVaalViperSummonSnakes, requested cast time {seconds:0.00} s"
                : a.Effect == MonsterCandidateCues.ViperCausticSpark && m.Variety?.Row == 7817
                    ? $"0x01d1 monster 0x{id:x} ({m.Label}) plays low_attack for LegionVaalViperCausticSpark, requested cast time {seconds:0.00} s"
                : a.Summon is { KeepsAttack: false }
                    ? (summonFallbackOrientation
                        ? $"0x01b9 monster 0x{id:x} ({m.Label}) turns to summon, requested cast time {seconds:0.00} s"
                        : $"0x01d1 monster 0x{id:x} ({m.Label}) summons, requested cast time {seconds:0.00} s")
                : $"0x01ab monster 0x{id:x} ({m.Label}) attacks the player with {(a.Effect is int used ? SkillsFor(player).EffectId(used) : null) ?? "its attack"} 0x{a.SkillId:x4}, requested attack time {seconds:0.00} s")
            : null)) return false;
        if (trace && seconds != requestedSeconds)
            Console.WriteLine($"[gateway] monster 0x{id:x} ({m.Label}) skill 0x{a.SkillId:x4} sequence {seq} accepted at {startedAt:0.000}, duration {seconds:0.000} s");
        if (MonsterKitHooks.HasActionLifecycleObservers && BossKits.EffectOf(m, a) is int observedEffect)
        {
            MonsterKitHooks.NotifyActionLifecycle(player, id, m, observedEffect, MonsterKitHooks.ActionLifecyclePhase.Started, startedAt);
            double remaining = Math.Max(0, startedAt + seconds - AreaTime(player));
            SendAfter(player, remaining, () =>
            {
                if (MonsterActionCurrent(player, id, m, action))
                    MonsterKitHooks.NotifyActionLifecycle(player, id, m, observedEffect, MonsterKitHooks.ActionLifecyclePhase.Ended, AreaTime(player));
                return Task.CompletedTask;
            });
        }
        if (totemChannel || a.Effect is MercenaryFlameblastEffect or MercenaryBlightEffect)
        {
            // These channels send their own finish packet at the actual release time.
        }
        else if (kosisBeam)
        {
            SendAfter(player, Math.Max(0, kosisBeamEnd - AreaTime(player)),
                () => SendWorldRecord(player, id, [], $"0x01ae+0x01ac Kosis 0x{id:x} beam 0x{seq:x4} ended", atGate: () =>
                {
                    using var mutation = ProjectileMutation(player);
                    if (!MonsterPresent(player, id, m) || KosisBeamOf(m) != (action, seq)) return null;
                    ClearKosisBeam(m);
                    return [.. InstanceProtocol.ChannelFinished(id, seq), .. InstanceProtocol.ActionEnded(id)];
                }));
        }
        else if (!totemChannel && a.Effect is not (MercenaryDivineIreEffect or MercenaryChargedDash) && a.Summon is null && ((a.Effect == TempleScholarIncinerate || BestiaryFireSpray.Handles(m.Variety, a.Effect)) && a.Projectile is not null
            || BossKits.EffectOf(m, a) is int channelEffect && channelEffect >= 0 && SkillsFor(player).IsChannelled(channelEffect)))
        {
            double remaining = Math.Max(0, startedAt + seconds - AreaTime(player));
            SendAfter(player, remaining, () => MonsterActionCurrent(player, id, m, action)
                ? SendWorldRecord(player, id, InstanceProtocol.ChannelFinished(id, seq), $"0x01ae monster 0x{id:x} channel 0x{seq:x4} ended")
                : Task.CompletedTask);
        }
        // A clip-only action (a dev command's NoContact) lands nothing: its hit or area belongs to the caller, which
        // sends it on its own clock. A zero-damage contact here would only play the clip's hit effect.
        if (a.NoContact) return true;
        if (a.Effect == MercenaryDivineIreEffect)
        {
            await RunMercenaryDivineIre(player, id, m, a, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (IsVaganSwordTornado(m.Variety?.Row, a.Effect))
        {
            if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds))
                await StartVaganSwordTornado(player, id, m, a, seq);
            return false;
        }
        // A module that owns this contact lands the hit itself; returning here still runs the swing's normal completion
        // (a clip-only action would leave the AI cadence waiting).
        if (MonsterKitHooks.HasContactOwners && MonsterKitHooks.OwnsContact(player, id, m, a)) return false;
        if (NapuatziSpectralVipers.Handles(m.Variety, a.Effect) && a.Summon is { } vipers)
        {
            await NapuatziSpectralVipers.Play(player, id, m, vipers, action, beamAim, startedAt, seconds);
            return false;
        }
        if (a.Effect == MercenaryChargedDash)
        {
            await RunMercenaryChargedDash(player, id, m, a, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (ScoutQuicksand.Handles(m, a.Effect) && a.Projectile is { } snipe)
        {
            await ScoutQuicksand.Play(player, id, m, a, snipe, action, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (a.Effect == MercenaryVaalFlameblastEffect)
        {
            double contact = startedAt + MonsterLaunchDelay(a, a.Release?.Fraction ?? .5, seconds);
            using (ProjectileMutation(player))
            {
                var session = EncounterProjectiles(player);
                session.ScheduleContact(GameServer.Core.Projectiles.ProjectileRuntime.Time(contact),
                    () => MonsterActionCurrent(player, id, m, action),
                    () => session.ReleaseMercenaryVaalFlameblast(id, m, a, areaAim, seq, seconds));
            }
            return false;
        }
        if (KaruiDashSlam.Handles(m.Variety, a.Effect))
        {
            await KaruiDashSlam.Play(player, id, m, action, beamOrigin, beamAim, startedAt, seconds);
            return false;
        }
        if (SinPurgerGroundBeams.Handles(m.Variety, a.Effect))
        {
            await SinPurgerGroundBeams.Play(player, id, m, action, beamOrigin, beamAim, startedAt, seconds);
            return false;
        }
        if (m.Variety?.Row == 7747 && a.Effect == ScorpionBackstab.Teleport)
        {
            await ScorpionBackstab.Play(player, id, m, action, startedAt, seconds);
            return false;
        }
        if (a.Effect == MercenaryBlightEffect)
        {
            await RunMercenaryBlight(player, id, m, a, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (a.Effect == MercenaryFlameblastEffect)
        {
            await RunMercenaryFlameblast(player, id, m, a, action, seq, startedAt, seconds, areaAim);
            return false;
        }
        if (a.Effect == MercenaryShockNovaEffect)
        {
            await RunMercenaryShockNova(player, id, m, a, action, seq, startedAt, seconds);
            return false;
        }
        if (a.Effect == BreachExpandingNovaEffect)
        {
            await RunBreachExpandingNova(player, id, m, a, action, seq, startedAt, seconds);
            return false;
        }
        if (totemChannel)
        {
            if (a.Effect == MercenaryWitherTotemEffect)
                await RunMercenaryWitherTotem(player, id, m, a, action, seq, startedAt, seconds, beamAim);
            else await RunMercenaryScorchingRayTotem(player, id, m, action, seq, startedAt, seconds, beamAim);
            return false;
        }
        if (a.Effect == MercenaryVaalWarchiefEffect && a.Proxy)
        {
            await RunMercenaryWarchiefSlam(player, id, m, a, action, seq, startedAt, seconds, beamAim);
            return false;
        }
        if (IsMercenaryArrowClone(a.Effect) && a.Projectile is { } cloneArrow)
        {
            double delay = .4 * seconds;
            double release = player.Connection.LockstepClient ? LockstepShotAt(startedAt, delay) : startedAt + delay;
            LaunchMonsterProjectile(player, id, m, a, cloneArrow, action, projectileAim, release, seq);
            return false;
        }
        if (IsMonsterBladefall(a.Effect))
        {
            int effect = a.Effect!.Value;
            ShowMonsterBladefall(player, id, m, effect);
            // Wait for the client's own start point: an interruption before it cancels the volleys, not one after it.
            double start = startedAt + seconds * MonsterBladefallStart(effect);
            if (ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, m, action, start)))
                ReleaseMonsterBladefall(player, id, m, a, beamOrigin, areaAim, seq, effect, startedAt, seconds);
            return false;
        }
        if (a.Effect == MercenaryBladefallEffect)
        {
            double contact = startedAt + MonsterLaunchDelay(a, a.Release?.Fraction ?? .5, seconds);
            if (await WaitMonsterActionTime(player, id, m, action, contact))
                ReleaseMercenaryBladefall(player, id, m, a, beamOrigin, areaAim, seq);
            return false;
        }
        if (a.Effect == MercenaryPurifyingFlameEffect)
        {
            double contact = startedAt + MonsterLaunchDelay(a, a.Release?.Fraction ?? .5, seconds);
            if (ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, m, action, contact)))
                await ReleaseMercenaryPurifyingFlame(player, id, m, a, action, seq, beamOrigin, areaAim);
            return false;
        }
        if (a.Effect == MercenaryArcEffect)
        {
            double contact = startedAt + MonsterLaunchDelay(a, a.Release?.Fraction ?? .5, seconds);
            uint targetId = player.Id;
            if (ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, m, action, contact)))
                await ReleaseMercenaryArc(player, id, m, a, action, seq, targetId);
            return false;
        }
        if (a.Effect == MercenarySnakingFissureEffect)
        {
            double contact = startedAt + MonsterLaunchDelay(a, a.Release?.Fraction ?? .5, seconds);
            if (ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, m, action, contact)))
            {
                var origin = beamOrigin;
                var aim = beamAim;
                var fissureArea = player.Area;
                MonsterAreaAfter(player, fissureArea, 0, () => MonsterActionRunning(fissureArea, id, m, action)
                    ? ReleaseMercenarySnakingFissure(player, id, m, a, seq, origin, aim) : Task.CompletedTask);
            }
            return false;
        }
        if (a.Effect == MercenarySunderEffect)
        {
            double contact = startedAt + MonsterLaunchDelay(a, a.Release?.Fraction ?? .5, seconds);
            if (ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, m, action, contact)))
            {
                var origin = beamOrigin;
                var aim = beamAim;
                var sunderArea = player.Area;
                MonsterAreaAfter(player, sunderArea, 0, () => MonsterActionRunning(sunderArea, id, m, action)
                    ? ReleaseMercenarySunder(player, id, m, a, seq, origin, aim) : Task.CompletedTask);
            }
            return false;
        }
        if (a.Effect == MercenarySoulrendEffect && a.Projectile is { } soulrend)
        {
            double contact = startedAt + MonsterLaunchDelay(a, a.Release?.Fraction ?? .5, seconds);
            if (ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, m, action, contact))
                && player.Instance is { } soulInstance)
            {
                var from = m.Walk.Position(AreaTime(player));
                var direction = (ProjectileSession.Vector(beamAim) - ProjectileSession.Vector(from)).Unit;
                ReleaseMercenaryProjectiles(player, AreaPlayersIn(soulInstance, player.Area), id, m, a, soulrend,
                    null, from, direction, seq);
            }
            return false;
        }
        if (a.Effect == TempleScholarIncinerate && a.Projectile is not null)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    ScheduleTempleIncinerate(player, id, m, a, action, beamAim, seq, startedAt, seconds);
            return false;
        }
        if (a.Projectile is { Metadata: KaruiFireArrow } fireArrow
            && LaunchFireSpray(player, id, m, a, fireArrow, action, beamOrigin, beamAim, seq, startedAt, seconds))
            return false;
        if (a.Effect == MercenaryShieldCrushEffect)
        {
            await ReleaseMercenaryShieldCrush(player, id, m, a, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (BestiaryFireSpray.Handles(m.Variety, a.Effect) && a.Projectile is { } fireSpray)
        {
            BestiaryFireSpray.Launch(player, id, m, a, fireSpray, action, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (a.Effect == MercenaryEyeOfWinterEffect && a.Projectile is { } eye)
        {
            double contact = startedAt + MonsterLaunchDelay(a, a.Release?.Fraction ?? .5, seconds);
            if (await WaitMonsterActionTime(player, id, m, action, contact))
            {
                using (ProjectileMutation(player))
                    if (MonsterActionCurrent(player, id, m, action))
                        ReleaseMercenaryEyeOfWinter(player, id, m, a, eye, beamAim, seq);
            }
            return false;
        }
        if (a.Effect == SandSpitterColdBarrage && a.Projectile is { } coldMortar && m.Variety is { } spitter
            && SkillsFor(player).MonsterContact(spitter.Id, "BarrageFireMain", seq) is { LengthMs: > 0, Contacts: { Count: > 1 } } spray)
        {
            var stats = NativeMonsterSkillStats(SkillsFor(player), SandSpitterColdBarrage, m.Level);
            bool scale = NativeMonsterStat(stats, Stat.UseScaledContactOffset) != 0;
            bool facesAway = NativeMonsterStat(stats, Stat.ActionShouldFaceAwayFromTarget) != 0;
            using (ProjectileMutation(player))
                foreach (var (milliseconds, point) in spray.Contacts)
                {
                    double fraction = Math.Clamp(milliseconds / (double)spray.LengthMs, 0, 1);
                    double delay = seconds * fraction;
                    var shot = a with { Release = new(spray.Animation, fraction,
                        scale ? point?.Scaled(spitter.ModelScale) : point, facesAway) };
                    double due = player.Connection.LockstepClient ? LockstepShotAt(startedAt, delay) : startedAt + delay;
                    LaunchMonsterProjectile(player, id, m, shot, coldMortar with { Count = 1 }, action, beamAim, due, seq);
                }
            return false;
        }
        if (a.Effect == BossMoves.GreustSpearBarrageEffect && a.Projectile is { } spear)
        {
            int nativeDuration = Math.Max(1, SkillsFor(player).CastTimeMs(BossMoves.GreustSpearBarrageEffect));
            foreach (int contactMs in BossMoves.GreustSpearThrowTimes)
                LaunchMonsterProjectile(player, id, m, a, spear, action, beamAim,
                    startedAt + seconds * Math.Clamp(contactMs / (double)nativeDuration, 0, 1), seq);
            return false;
        }
        // The blast only when the action that started is the suicide attack: a low-life monster's own swing that began
        // before its attack swap lands as that swing, even when the mark came while the swing's action was being sent.
        if (IsSuicideAttack(player, m, a))
        {
            double contact = ReleaseOrCustomContact(a, CustomAnimationContact(player, m, a, seq)) ?? 1;
            var blastTarget = m.Target ?? player;
            var blastInstance = player.Instance;
            if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds * contact))
                await ExplodeEssenceInsect(player, id, m, a, action, blastTarget, blastInstance);
            return false;
        }
        if (BossKits.EffectOf(m, a) == BossKits.PietyBeamEffect)
        {
            // All recipients use the original cast's aim and the shared instance clock. Each owns its hit gate,
            // defences, minions and cooldown, including after the original target dies or moves out of the sweep.
            var primary = RunPietyBeam(player, id, m, a, action, seq, startedAt, seconds, beamOrigin, beamAim);
            var peers = player.Instance?.Presence.PlayersExcept(player.Id);
            if (peers is { Length: > 0 })
                await Task.WhenAll(peers.Where(other => !other.Closed && !other.LeavingArea && ReferenceEquals(other.Instance, player.Instance))
                    .Select(other => RunPietyBeam(other, id, m, a, action, seq, startedAt, seconds, beamOrigin, beamAim)).Append(primary));
            else await primary;
            return false;
        }
        if (NamharimAttacks.IsNamharim(m.Variety) && a.Effect == NamharimAttacks.VineTrap)
        {
            await NamharimAttacks.PlantVineTrap(player, id, m, action, areaAim, startedAt, seconds);
            return false;
        }
        if (NamharimAttacks.IsProwl(m.Variety, a.Effect))
        {
            await NamharimAttacks.Prowl(player, id, m, action, beamOrigin, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (JanaarAttacks.IsDash(m.Variety, a.Effect))
        {
            await JanaarAttacks.Dash(player, id, m, action, beamOrigin, beamAim, startedAt, seconds);
            return false;
        }
        if (JanaarAttacks.IsScreech(m.Variety, a.Effect))
        {
            await JanaarAttacks.Screech(player, id, m, action, beamOrigin, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (HarvestChieftainStrike.IsCast(m.Variety, a.Effect))
        {
            await HarvestChieftainStrike.Play(player, id, m, action, beamOrigin, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (HarvestSquidBarrage.IsCast(m.Variety, a.Effect))
        {
            await HarvestSquidBarrage.Play(player, id, m, action, beamOrigin, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (HarvestHatchlingBurrow.IsCast(m.Variety, a.Effect))
        {
            await HarvestHatchlingBurrow.Play(player, id, m, action, beamOrigin, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (HarvestHoundBreath.IsCast(m.Variety, a.Effect))
        {
            await HarvestHoundBreath.Play(player, id, m, action, beamOrigin, beamAim, startedAt, seconds);
            return false;
        }
        if (HarvestSpikebackBarrage.IsCast(m.Variety, a.Effect))
        {
            await HarvestSpikebackBarrage.Play(player, id, m, action, beamOrigin, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (m.Variety is { } vulture && a.Effect == HarvestVultureSwarm.Cast
            && HarvestVultureSwarm.Handles(vulture, HarvestVultureSwarm.Cast))
        {
            await HarvestVultureSwarm.Play(player, id, m, action, beamOrigin, beamAim, startedAt, seconds);
            return false;
        }
        if (HarvestDevourerRing.IsCast(m.Variety, a.Effect))
        {
            await HarvestDevourerRing.Play(player, id, m, action, beamOrigin, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (HarvestIguanaBreath.Handles(m.Variety, a.Effect))
        {
            await HarvestIguanaBreath.Play(player, id, m, a, action, beamOrigin, beamAim, startedAt, seconds);
            return false;
        }
        if (HarvestLanternSporeBlast.IsCast(m.Variety, a.Effect))
        {
            await HarvestLanternSporeBlast.Play(player, id, m, action, beamOrigin, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (LioneyeDelayedBarrage.Handles(m.Variety, a.Effect))
        {
            await LioneyeDelayedBarrage.Play(player, id, m, a, action, beamOrigin, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (LioneyeRetractArrows.Handles(m.Variety, a.Effect))
        {
            await LioneyeRetractArrows.Play(player, id, m, a, action, startedAt, seconds, seq);
            return false;
        }
        if (BreachMassFlicker.Handles(m.Variety, a.Effect))
        {
            await BreachMassFlicker.Play(player, id, m, a, action, startedAt, seconds, seq);
            return false;
        }
        if (AukunaFlickerThrust.Handles(m.Variety, a.Effect))
        {
            await AukunaFlickerThrust.Play(player, id, m, a, action, startedAt, seconds, seq);
            return false;
        }
        if (m.Variety?.Row == 6688 && a.Effect == SiloGasMortar && a.Projectile is { } gas)
        {
            await RunSiloGasMortar(player, id, m, a, gas, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (IsCarnagePillarBoneSpire(m.Variety, a.Effect))
        {
            double contact = CustomAnimationContact(player, m, a, seq)
                ?? (string.IsNullOrEmpty(a.AnimationKey) ? StanceContact(player, m, a, seq) : null) ?? .6;
            await RunCarnagePillarBoneSpire(player, id, m, a, action, startedAt + seconds * contact, beamOrigin, beamAim);
            return false;
        }
        if (IsWickerRighteousFire(m.Variety, a.Effect))
        {
            double contact = CustomAnimationContact(player, m, a, seq)
                ?? (string.IsNullOrEmpty(a.AnimationKey) ? StanceContact(player, m, a, seq) : null) ?? .6;
            if (ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, m, action, startedAt + seconds * contact)))
                ArmWickerRighteousFire(player, id, m, a);
            return false;
        }
        if (IsSprigganPod(m.Variety, a.Effect))
        {
            await RunSprigganPod(player, id, m, action, startedAt, seconds, beamAim, seq);
            return false;
        }
        if (IsHarvestChimeralSpikes(m.Variety, a.Effect))
        {
            await RunHarvestChimeralSpikes(player, id, m, action, startedAt, seconds, beamAim, seq);
            return false;
        }
        if (IsHarvestCrabFissures(m.Variety, a.Effect))
        {
            await RunHarvestCrabFissures(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (IsLioneyeFlare(m.Variety, a.Effect))
        {
            await RunLioneyeFlare(player, id, m, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (ErebixCurtain.Handles(m.Variety, a.Effect) && a.Projectile is { } despairOrb)
        {
            await ErebixCurtain.Launch(player, id, m, a, despairOrb, action, seq, startedAt, beamAim);
            return false;
        }
        if (a.ComboSteps is { Count: > 0 })
        {
            await MonsterCombos.RunComboAsync(player, id, m, a, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (m.Variety?.Row == 10652 && a.Effect == PitAbominationCrystal)
        {
            await RunPitAbominationCharge(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (UsesPitSerpentCrystals(m.Variety, a.Effect))
        {
            await RunPitSerpentCrystals(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (UsesPitStriderToss(m.Variety, a.Effect))
        {
            LaunchPitStriderSpears(player, id, m, action, seq, startedAt, seconds, beamAim);
            return false;
        }
        if (UsesPitStriderBlades(m.Variety, a.Effect))
        {
            await RunPitStriderBlades(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (UsesPitPrimordialLeap(m.Variety, a.Effect))
        {
            await RunPitPrimordialLeap(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (UsesPitCrystalBreath(m.Variety, a.Effect))
        {
            await RunPitCrystalBreath(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (UsesBreachSpikerBarrage(m.Variety, a.Effect))
        {
            LaunchBreachSpikerBarrage(player, id, m, a, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (UsesBreachDemonFireballs(m.Variety, a.Effect) && a.Projectile is { } demonFireball)
        {
            LaunchBreachDemonFireballs(player, id, m, a, demonFireball, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (UsesBreachDemonFlame(m.Variety, a.Effect))
        {
            await RunBreachDemonFlame(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (IsBreachPaleCharge(m.Variety, a.Effect))
        {
            await RunBreachPaleDash(player, id, m, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (UsesBreachSniperLaser(m.Variety, a.Effect))
        {
            await RunBreachSniperLaser(player, id, m, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (UsesBreachBatSpines(m.Variety, a.Effect) && a.Projectile is { } batSpine)
        {
            LaunchBreachBatSpines(player, id, m, a, batSpine, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (UsesMonsterIceCrash(m.Variety, a.Effect))
        {
            await RunMonsterIceCrash(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (a.Effect == ExileFrostWallEffect)
        {
            double contact = ReleaseOrCustomContact(a, CustomAnimationContact(player, m, a, seq))
                ?? (string.IsNullOrEmpty(a.AnimationKey) ? StanceContact(player, m, a, seq) : null) ?? .5;
            if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds * contact))
                using (ProjectileMutation(player))
                    if (MonsterActionCurrent(player, id, m, action))
                        EncounterProjectiles(player).ReleaseExileFrostWall(id, m, beamOrigin, areaAim);
            return false;
        }
        if (ThornmaulWall(m.Variety, a.Effect))
        {
            await RunThornmaulWalls(player, id, m, action, beamOrigin, beamAim, startedAt, seconds);
            return false;
        }
        if (IsLegionArrowRain(m.Variety, a.Effect))
        {
            double release = startedAt + seconds * (m.Variety!.Row == 7709 ? 1.28421 / 1.6 : .992994 / 2);
            if (ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, m, action, release)))
                ScheduleLegionArrowRain(player, id, m, a, beamAim);
            return false;
        }
        if (IsExpeditionLaser(m.Variety, a.Effect))
        {
            await RunExpeditionLaser(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (IsExpeditionBalls(m.Variety, a.Effect))
        {
            await RunExpeditionBalls(player, id, m, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (IsExpeditionReap(m.Variety, a.Effect))
        {
            await RunExpeditionReap(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (m.Variety?.Row == 9299 && a.Effect == ExpeditionScytheDash)
        {
            await RunExpeditionScytheDash(player, id, m, action, startedAt, seconds, beamAim);
            return false;
        }
        if (m.Variety?.Row == 9276 && a.Effect == ExpeditionRain)
        {
            await RunExpeditionRain(player, id, m, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (BetrayalVines.Handles(m.Variety, a.Effect))
        {
            await ReleaseBetrayalVines(player, id, m, action, areaAim, startedAt + seconds * BetrayalVines.ContactFraction);
            return false;
        }
        if (ErsiVolatileRing.Handles(m.Variety, a.Effect))
        {
            await ErsiVolatileRing.Resolve(player, id, m, action, beamOrigin, beamAim, startedAt, seconds, seq);
            return false;
        }
        if (m.Variety?.Row == 9413 && a.Effect is BeidatProjectiles.AxeThrow or BeidatProjectiles.Snipe)
        {
            if (a.Effect == BeidatProjectiles.Snipe)
                await BeidatProjectiles.FireSnipe(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim, seq);
            else
                await BeidatProjectiles.ThrowAxes(player, id, m, action, startedAt, seconds, beamOrigin, beamAim, seq);
            return false;
        }
        if (a.Effect == 8467)
        {
            await SolarCannon(player, id, m, a, action, startedAt, seconds, beamAim, seq);
            return false;
        }
        if (a.Effect is 4308 or 4316)
        {
            await ScreechWave(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim, seq);
            return false;
        }
        if (a.Effect == MercenaryBurrow)
        {
            await RunMercenaryBurrow(player, id, m, a, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (m.Variety?.Row == 6207 && a.Effect == 5940)
        {
            await DoubleSlash(player, id, m, a, action, startedAt, seconds, beamAim, seq);
            return false;
        }
        if (m.Variety?.Row == 4557 && a.Effect == 4256)
        {
            await Tendrils(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim, seq);
            return false;
        }
        if (a.Effect == MercenaryDoubleStrike)
        {
            await RunMercenaryDoubleStrike(player, id, m, a, action, seq, startedAt, seconds);
            return false;
        }
        if (a.Effect == AbyssVendigoComboAttack)
        {
            await RunAbyssVendigoCombo(player, id, m, a, action, seq, startedAt, seconds);
            return false;
        }
        if (a.Effect is MercenaryTunnelslam or UtulaRemoteSlam)
        {
            double release = StanceContact(player, m, a, seq) ?? 0.5;
            if (await WaitMonsterActionTime(player, id, m, action, startedAt + seconds * release))
                ReleaseMercenaryTunnelslam(player, id, m, a, beamOrigin, beamAim, seq);
            return false;
        }
        if (a.Effect == MercenaryLacerate)
        {
            await RunMercenaryLacerate(player, id, m, a, action, seq, startedAt, seconds, beamOrigin, beamAim);
            return false;
        }
        if (a.Effect is int directed && MonsterDirectedAttacks.Handles(directed))
        {
            await MonsterDirectedAttacks.Run(player, id, m, a, action, startedAt, seconds, beamOrigin, beamAim, seq);
            return false;
        }
        if (a.Effect == HydraDoomArrowEffect && m.Variety?.Row == 5176)
        {
            await RunHydraDoomArrow(player, id, m, a, action, beamOrigin, beamAim, startedAt, seconds);
            return false;
        }
        ushort? actionType = a.Effect is int activeEff ? SkillsFor(player).ActionHash(activeEff) : null;
        if (m.Variety?.Row == TempleQueen.Row && a.Effect is 3387 or 3389 or 3392 or 3395 or 3398)
        {
            await TempleQueen.Cast(player, id, m, a, action, seq, beamOrigin, beamAim, startedAt, seconds);
            return false;
        }
        if (actionType == ChargedBlastAction && a.Effect is int chargedEffect
            && a.Summon is null && a.Trap is null && a.AreaRadius > 0)
        {
            await RunMonsterChargedBlast(player, id, m, a, chargedEffect, action, areaAim, startedAt, seconds, seq);
            return false;
        }
        if (a.Effect == MassSummonBloodRavensEffect && a.Summon is { } ravens && m.Variety is { } bloodwing
            && SkillsFor(player).MonsterContact(bloodwing.Id, "SpellAreaOfEffect", seq)
                is { LengthMs: > 0, Contacts: { } contacts } ravenClip && contacts.Count >= ravens.Count)
        {
            // BlackguardInquisitorBoss.act has six contacts in spellcast1. The skill requests only five birds.
            var single = ravens with { Count = 1 };
            for (int i = 0; i < ravens.Count; i++)
            {
                double releaseAt = startedAt + seconds * contacts[i].Ms / ravenClip.LengthMs;
                var next = await WaitSharedMonsterAction(player, id, m, action, releaseAt);
                if (!ContinueMonsterAction(ref player, next)) return false;
                await MonsterSummon(player, id, m, single, beamOrigin, onSpawn: null, exactAim: true);
            }
            return false;
        }
        // The contact: the clip's keyframe (the Spitter's attack1 spits at 37.5 % of the attack; GGG's melee hits land by
        // their clip too), half the attack time without rig data. A weapon-stanced monster's skill lands on its stance
        // clip's contact, ahead of the native melee clock.
        double? stanceContact = a.Release is null && string.IsNullOrEmpty(a.AnimationKey) ? StanceContact(player, m, a, seq) : null;
        if (stanceContact is null && string.IsNullOrEmpty(a.AnimationKey) && a.Effect is int rain && MonsterBlastRain(rain) && m.Variety is { } archer
            && SkillAnimations.Key(SkillsFor(player), rain, DualWields(archer)) is { } shotKey)
            stanceContact = SkillsFor(player).MonsterContact(archer.Id, shotKey, seq)?.ContactFraction;
        double? customAnimContact = CustomAnimationContact(player, m, a, seq);
        double? releaseContact = ReleaseOrCustomContact(a, customAnimContact);
        int repeats = area ? 0 : AreaSpellRepeats(player, m, a);
        async Task<bool> NextCast(int cast) => await WaitMonsterActionTime(player, id, m, action,
            startedAt + contactDelay + cast * CastPeriod(player, seconds));
        // Hillock's contact also starts the triggered geometry. The melee batch only commits hits.
        if (AreaSetup.Runs(player) && repeats == 0 && arcMinion is null && !hillockSlam && a.Effect != PietyArcEffect && !area && a.AreaRadius <= 0 && a.Hits <= 1 && a.Summon is null && a.Trap is null
            && a.Strike is null && a.Storm is null && a.Projectile is null && actionType != VaalGlacialHammerAction
            && a.Effect != MercenarySmite && !ShouldUseOrdinaryMonsterProjectileFlight(a))
        {
            bool useClock = meleeClock && stanceContact is null && customAnimContact is null;
            double contactAt = useClock ? 0 : startedAt + seconds * (releaseContact ?? stanceContact ?? (walkUp && string.IsNullOrEmpty(a.AnimationKey) && m.Variety is { } variety
                ? SkillsFor(player).MonsterContact(variety.Id, "Melee", seq)?.ContactFraction : null) ?? 0.5);
            QueueMonsterMeleeContact(player, cadence, id, m, action, seq, a, useClock, contactAt, beamAim);
            return true;
        }
        if (meleeClock && stanceContact is null && customAnimContact is null)
        {
            if (!await WaitMonsterMeleeContact(player, id, m, action)) return false;
        }
        else
        {
            // Other contacts retain their fraction of the attack time, or half without rig data. A known melee
            // clock does not select this unused fallback or load the legacy contact corpus at its first swing.
            double? summonContact = a.Effect == CarrionQueenSpawnEffect && m.Variety is { } queen
                ? SkillsFor(player).MonsterContact(queen.Id, "SpellAreaOfEffect", seq)?.ContactFraction : null;
            double contact = releaseContact ?? stanceContact ?? summonContact ?? (walkUp && string.IsNullOrEmpty(a.AnimationKey) && m.Variety is { } variety
                ? SkillsFor(player).MonsterContact(variety.Id, "Melee", seq)?.ContactFraction : null) ?? 0.5;
            // A delayed spark's cast goes on as any cast does and also leaves its daemon's nova where it was aimed.
            if (a.Effect is int sparkCast && SparkSummonOf(m.Variety, sparkCast) is int sparkSummon)
                DelayedSparkNova(player, id, m, a, sparkSummon, action, seq,
                    startedAt + MonsterLaunchDelay(a, contact, seconds), areaAim);
            if (a.Projectile is { } mercenaryBarrage && a.Effect is int barrageSkill && IsMercenaryBarrage(barrageSkill))
            {
                var stats = GolemData.Skill(SkillsFor(player), barrageSkill, m.Level).Stats;
                int Get(uint stat) => stats.GetValueOrDefault(stat);
                int count = (int)Math.Clamp((long)Math.Max(1, Get(Stat.BaseNumberOfProjectiles))
                    + Get(Stat.NumberOfAdditionalProjectiles) + Get(Stat.NumberOfAdditionalArrows)
                    + Get(Stat.BarrageNumOfAdditionalProjectiles) + m.Effects.AdditionalProjectiles, 1, 256);
                int extra = Math.Clamp(Get(Stat.BarrageFinalVolleyFiresXAdditionalProjectilesSimultaneously), 0, 255);
                double first = MonsterLaunchDelay(a, contact, seconds);
                double interval = Math.Max(0, seconds - first) / count;
                for (int i = 0; i < count; i++)
                {
                    double delay = first + i * interval;
                    double releaseAt = player.Connection.LockstepClient ? LockstepShotAt(startedAt, delay) : startedAt + delay;
                    var group = mercenaryBarrage with { Count = i == count - 1 ? 1 + extra : 1 };
                    LaunchMonsterProjectile(player, id, m, a, group, action, projectileAim, releaseAt, seq);
                }
                return false;
            }
            if (a.Projectile is { Count: > 1 } barrageShot && a.Effect is int seqBarrage
                && seqBarrage is not (MercenaryConflagrationEffect or MercenaryVaalLightningArrow)
                && BossMoves.IsSequentialBarrage(SkillsFor(player), seqBarrage))
            {
                var barrageStats = NativeMonsterSkillStats(SkillsFor(player), seqBarrage, m.Level);
                int count = MonsterVolleyCount(m, barrageShot.Count, barrageStats);
                double first = MonsterLaunchDelay(a, contact, seconds);
                // The contact marks the first release. Fit the remaining arrows inside the same action.
                double interval = Math.Max(0, seconds - first) / count;
                var arrow = barrageShot with { Count = 1, SpreadRadians = 0 };
                for (int i = 0; i < count; i++)
                {
                    double delay = first + i * interval;
                    double releaseAt = player.Connection.LockstepClient ? LockstepShotAt(startedAt, delay) : startedAt + delay;
                    LaunchMonsterProjectile(player, id, m, a, arrow, action, projectileAim, releaseAt, seq);
                }
                return false;
            }
            if (a.Projectile is not null && a.Effect is int barrageEffect
                && BossMoves.BarrageOf(SkillsFor(player), barrageEffect, m.Level, CastPeriod(player, seconds)) is { } pendingBarrage)
                m.BusyUntil = Math.Max(m.BusyUntil,
                    startedAt + MonsterLaunchDelay(a, contact, seconds) + (pendingBarrage.Count - 1) * pendingBarrage.Seconds + player.LockstepActionTail);
            if (player.Connection.LockstepClient && a.Effect != MercenaryConflagrationEffect
                && a.Projectile is { Variation: > 0, Lobbed: false } nativeProjectile)
            {
                // Like the player's native shot, the monster emits at the end of the frame that crosses contact.
                // Starting between frames lets the server hit a moving player before the visible flight reaches them.
                double firstShot = MonsterLaunchDelay(a, contact, seconds);
                LaunchMonsterProjectile(player, id, m, a, nativeProjectile, action, projectileAim, LockstepShotAt(startedAt, firstShot), seq);
                if (a.Effect is int nativeEffect
                    && BossMoves.BarrageOf(SkillsFor(player), nativeEffect, m.Level, CastPeriod(player, seconds)) is { } casts)
                    for (int i = 1; i < casts.Count; i++)
                        LaunchMonsterProjectile(player, id, m, a, nativeProjectile, action, null,
                            LockstepShotAt(startedAt, firstShot + i * casts.Seconds), seq, turn: true);
                return false;
            }
            contactDelay = MonsterLaunchDelay(a, contact, seconds);
            if (a.AreaHitsAllPlayers || viperSnakes || sharedContact)
            {
                var next = await WaitSharedMonsterAction(player, id, m, action, startedAt + contactDelay);
                if (!ContinueMonsterAction(ref player, next)) return false;
            }
            else if (!await WaitMonsterActionTime(player, id, m, action, startedAt + contactDelay)) return false;
        if (a.Effect is int slamEffect && IsMercenaryTectonicSlam(slamEffect))
        {
            await ReleaseMercenaryTectonicSlam(player, id, m, a, slamEffect, action, seq, beamOrigin, beamAim);
            return false;
        }
        if (a.Effect == MercenaryHolyHammers)
        {
            await ReleaseMercenaryHolyHammers(player, id, m, a, action, seq, beamOrigin, beamAim);
            return false;
        }
        }
        if (a.Effect == MercenaryPhysicalBeaconEffect)
        {
            await PlaceMercenaryPhysicalBeacons(player, id, m, a, action, areaAim);
            return false;
        }
        if (a.Effect == MercenaryConflagrationEffect)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    ReleaseMercenaryConflagration(player, id, m, a, areaAim, seq, startedAt);
            return false;
        }
        if (a.Effect == MercenaryHolySweep)
        {
            await ReleaseMercenaryHolySweep(player, id, m, a, action, seq, beamAim);
            return false;
        }
        if (hillockSlam && !await MonsterNativeCombatCues.TriggerGeometry(player, id, m, action, a, beamAim, seq))
            return false;
        if (a.Summon is { KeepsAttack: false } summon)
        {
            if (a.Effect == CarrionQueenSpawnEffect && LivingSummonsLocked(player, id, summon) >= summon.Limit)
                return false;
            if (a.Effect == 5572 && a.Projectile is { } orbMortar)
                LaunchMonsterProjectile(player, id, m, a with { Damage = DamagePacket.Empty }, orbMortar,
                    action, projectileAim, sequence: seq);
            else if (viperSnakes)
            {
                // EffectDrivenSkill 14 centres on the locked cell, facing along the cast. Its size is
                // fixed at 25 cells for 175 art units (141a54a70). One impact has three summon events.
                double contact = AreaTime(player);
                if (!await TriggerAt(player, id, m, action, seq, a, beamOrigin, beamAim)) return false;
                double facing = Math.Atan2(beamAim.Y - beamOrigin.Y, beamAim.X - beamOrigin.X);
                var single = summon with { Count = 1 };
                foreach (var (delay, offset) in BossSummons.SnakeSpawns)
                {
                    var next = await WaitSharedMonsterAction(player, id, m, action, contact + delay);
                    if (!ContinueMonsterAction(ref player, next)) return false;
                    var cell = MonsterCombos.ComputeEventOrigin(beamAim, offset.Scaled(25 * WorldUnits.PerCell / 175), facing);
                    await MonsterSummon(player, id, m, single, cell, onSpawn: null, exactAim: true);
                }
            }
            else
                await MonsterSummon(player, id, m, summon, summonAim);
            return false;
        }
        if (a.Effect == MercenaryDivineRetribution)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    EncounterProjectiles(player).ReleaseMercenaryDivineRetribution(id, m, a, beamOrigin, areaAim, seq);
            return false;
        }
        if (a.Effect == MercenaryKineticRain)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    ReleaseMercenaryKineticRain(player, id, m, a, m.Walk.Position(AreaTime(player)), beamAim, seq);
            return false;
        }
        // A storm in a trap (Rima's Ice Storm) falls where the trap goes off.
        if (a.Storm is { } storm && a.Trap is null)
        {
            // Its falls begin as the cast ends and run for the skill's own duration, one per delay;
            // each fall resolves on the server where the bolt would have landed (no lobbed bolt per fall:
            // the client draws the storm from the cast). The falls outlive the action, so they stop with
            // the monster, not with the action.
            MonsterFirestormStorm(player, id, m, a, action, storm, startedAt + seconds, stormAim, seq);
            return false;
        }
        if (a.Trap is { } payload)
        {
            await ThrowMonsterTraps(player, id, m, a, payload, areaAim);
            return false;
        }
        if (a.Effect == MercenaryScourstorm && a.Ground is { } scourstorm)
        {
            var releaseArea = player.Area;
            if (MonsterActionCurrent(player, id, m, action) && GroundKindOf(scourstorm.Type, scourstorm.ArtVariation) is { } kind)
            {
                var own = GolemData.Skill(SkillsFor(player), MercenaryScourstorm, m.Level).Stats;
                double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    key => m.Effects[key], own.GetValueOrDefault);
                int damage = scourstorm.Stats.GetValueOrDefault(Stat.BaseChaosDamageTakenPerMinute);
                var stats = new Dictionary<uint, int>(scourstorm.Stats)
                {
                    [Stat.BaseChaosDamageTakenPerMinute] =
                        (int)Math.Clamp(Math.Round(m.Effects.OverTime(damage, DamageType.Chaos)), 0, int.MaxValue),
                };
                await PlaceHostileGround(player, id, kind, stats, m.Walk.Position(AreaTime(player)),
                    scourstorm.Radius * m.Effects.AreaScaleFactor, duration, expectedArea: releaseArea, attachedTo: m);
            }
            return false;
        }
        if (a.Effect == MercenaryMoltenWell && a.Ground is { } well)
        {
            var releaseArea = player.Area;
            if (MonsterActionCurrent(player, id, m, action) && GroundKindOf(well.Type, well.ArtVariation) is { } fire)
            {
                int damage = well.Stats.GetValueOrDefault(Stat.BaseFireDamageTakenPerMinute);
                var stats = new Dictionary<uint, int>(well.Stats)
                {
                    [Stat.BaseFireDamageTakenPerMinute] =
                        (int)Math.Clamp(Math.Round(m.Effects.OverTime(damage, DamageType.Fire)), 0, int.MaxValue),
                };
                await PlaceHostileGround(player, id, fire, stats, areaAim, well.Radius * m.Effects.AreaScaleFactor,
                    well.Seconds, combatParticipants: m.CombatParticipants, expectedArea: releaseArea);
            }
            return false;
        }
        if (a.Effect is MercenaryConvictionWave or MercenaryReturningConvictionWave)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    EncounterProjectiles(player).ReleaseMonsterConvictionWave(id, m, a, beamOrigin, beamAim, seq);
            return false;
        }
        if (a.Effect == MercenaryMeteorUpheavalEffect)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    EncounterProjectiles(player).ReleaseMercenaryMeteorUpheaval(id, m, a, beamOrigin, beamAim, seq);
            return false;
        }
        if (a.Effect == MercenaryChaosCascadeEffect)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    EncounterProjectiles(player).ReleaseMercenaryChaosCascade(id, m, a, beamOrigin, beamAim, seq);
            return false;
        }
        if (a.Effect == MercenaryVoidSphereEffect)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    EncounterProjectiles(player).ReleaseMercenaryVoidSphere(id, m, a, areaAim, seq);
            return false;
        }
        if (a.Effect == MercenaryVoltaxicBurstEffect)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    EncounterProjectiles(player).ReleaseMercenaryVoltaxicBurst(id, m, a, seq);
            return false;
        }
        if (a.Effect == MercenaryFrostBombEffect)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    EncounterProjectiles(player).ReleaseMercenaryFrostBomb(id, m, a, areaAim, seq);
            return false;
        }
        if (a.Effect == MercenaryStaticBallEffect)
        {
            using (ProjectileMutation(player))
                if (MonsterActionRunning(player.Area, id, m, action))
                    ProjectilesFor(player).ReleaseMercenaryStaticBall(id, m, a, areaAim);
            return false;
        }
        if (MonsterStormOrb(a.Effect))
        {
            using (ProjectileMutation(player))
            {
                if (MonsterActionCurrent(player, id, m, action))
                    EncounterProjectiles(player).ReleaseHostileStormOrb(id, m, a, areaAim);
            }
            return false;
        }
        if (a.Effect == MercenaryElementalTornado)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    EncounterProjectiles(player).ReleaseMercenaryTornado(id, m, a, seq, beamOrigin, areaAim);
            return false;
        }
        if (a.Effect == MercenaryArtilleryBallista && a.Proxy)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    ReleaseMercenaryArtilleryBallista(player, id, m, a, beamOrigin, areaAim, seq);
            return false;
        }
        if (a.Effect == MercenaryStormRain)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    ReleaseMercenaryStormRain(player, id, m, a, beamOrigin, areaAim, seq, startedAt);
            return false;
        }
        if (a.Effect == MercenaryToxicRain)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    ReleaseMercenaryToxicRain(player, id, m, a, areaAim, seq);
            return false;
        }
        if (a.Effect == MercenaryTrarthusBlastRain)
        {
            if (MonsterActionRunning(player.Area, id, m, action))
                ReleaseMercenaryTrarthusBlastRain(player, id, m, a, beamOrigin, areaAim, seq, startedAt);
            return false;
        }
        if (a.Effect == MercenaryBladeVortexEffect)
        {
            if (MonsterActionRunning(player.Area, id, m, action))
                ReleaseMercenaryBladeVortex(player, id, m, a);
            return false;
        }
        if (a.Effect == MercenaryBaneEffect)
        {
            await ApplyMercenaryBane(player, id, m, a, areaAim);
            return false;
        }
        if (a.Effect == MercenaryDesecrate)
        {
            bool Current() => MonsterActionCurrent(player, id, m, action);
            if (!Current()) return false;
            if (a.Ground is { } desecrate && GroundKindOf(desecrate.Type, desecrate.ArtVariation) is { } kind)
            {
                var own = GolemData.Skill(SkillsFor(player), MercenaryDesecrate, m.Level).Stats;
                int rawMs = own.GetValueOrDefault(Stat.BaseSkillEffectDuration,
                    (int)Math.Round(desecrate.Seconds * 1000));
                double groundSeconds = SkillDurationModifiers.Seconds(rawMs, key => m.Effects[key], own.GetValueOrDefault);
                int rawDamage = own.GetValueOrDefault(Stat.BaseChaosDamageToDealPerMinute);
                var stats = new Dictionary<uint, int>(desecrate.Stats)
                {
                    [Stat.BaseChaosDamageTakenPerMinute] =
                        (int)Math.Clamp(Math.Round(m.Effects.OverTime(rawDamage, DamageType.Chaos)), 0, int.MaxValue),
                };
                await PlaceHostileGround(player, id, kind, stats, areaAim,
                    desecrate.Radius * m.Effects.AreaScaleFactor, groundSeconds,
                    combatParticipants: m.CombatParticipants, expectedArea: player.Area);
            }
            await DesecrateMonsterCorpses(player, id, m, MercenaryDesecrate, areaAim, Current);
            return false;
        }
        if (a.Effect == MercenarySmokeMine)
        {
            await ThrowMercenarySmokeMine(player, id, m, a, areaAim, action);
            return false;
        }
        if (a.Effect == MercenaryFrostWall)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    PlaceMonsterFrostWall(player, id, m, a, MercenaryFrostWall, beamOrigin, areaAim, seq);
            return false;
        }
        if (a.Effect == MercenaryFlameWallEffect)
        {
            await PlaceMercenaryFlameWall(player, id, m, beamOrigin, areaAim,
                () => MonsterActionCurrent(player, id, m, action));
            return false;
        }
        if (MonsterBlastRain(a.Effect) && a.AreaRadius > 0)
        {
            if (MonsterActionCurrent(player, id, m, action))
                await ReleaseMonsterBlastRain(player, id, m, a, areaAim, seq);
            return false;
        }
        if (a.Effect == ExileVaalColdSnap && a.Ground is not null)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    ReleaseExileVaalColdSnap(player, id, m, a, seq);
            return false;
        }
        if (a.Effect == AurelioVortex)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, m, action))
                    ProjectilesFor(player).ReleaseAurelioVortex(id, m, a, beamAim, seq);
            return false;
        }
        if (IsHostilePerforate(a.Effect))
        {
            ReleaseHostilePerforate(player, id, m, a, action, beamAim, seq);
            return false;
        }
        if (m.Variety is { Row: 8697 } iceSapling && a.Effect == 10193)
        {
            ReleaseIceSaplingPrison(player, id, m, iceSapling, a, action, seq, beamOrigin, beamAim);
            return false;
        }
        if (m.Variety?.Row == 8720 && a.Effect == 9720)
        {
            SendAfter(player, 0, () => DeployShadeChains(player, id, m, areaAim));
            return false;
        }
        if (m.Variety is { Row: 8720 } shade && a.Effect is >= 8628 and <= 8637)
        {
            await ReleaseShadeCoffin(player, id, m, shade, a, beamOrigin, beamAim);
            return false;
        }
        if (m.Variety is { Row: 8700 } sapling && a.Effect == 9866)
        {
            await PlaceIceSaplingRunes(player, id, m, sapling, a, areaAim);
            return false;
        }
        if (a.Strike is { } strike)
        {
            if (m.Variety?.Row == 5993 && a.Effect == 6004)
            {
                var skills = SkillsFor(player);
                var stats = GolemData.Skill(skills, 6004, skills.MaxLevelAt(6004, m.Level)).Stats;
                int count = 1 + Math.Max(0, stats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles));
                var spots = BossMoves.StrikeSpots(areaAim, 2 * (count - 1), 12, AreaRng(player), player.Layout, player.Barrier);
                foreach (var spot in spots.Prepend(areaAim).Distinct().Take(count))
                    await PlaceMonsterMarker(player, id, m, a, strike, spot);
                return false;
            }
            // A hazard that stays (BossMoves.Strikes: Merveil's geysers): several come up, the first under the player and
            // the rest around it, and each strikes again while its art stands.
            if (a.Effect is int strikeEffect && BossMoves.StrikeOf(SkillsFor(player), strikeEffect, m.Level) is { } many)
            {
                var rings = BossMoves.RingsOf(SkillsFor(player).EffectId(strikeEffect));
                List<(int X, int Y)> otherSpots = rings is not null
                    ? BossMoves.RingSpots(areaAim, rings, player.Layout, player.Barrier)
                    : BossMoves.StrikeSpots(areaAim, many.Count - 1, many.Spread, AreaRng(player), player.Layout, player.Barrier);
                List<(int X, int Y)> spots = [areaAim, .. otherSpots];
                for (int i = 0; i < spots.Count; i++)
                {
                    // The ring strikes of a ring layout (Brutus's spiked ground) are the field's own visual: only the
                    // centre strike lands the damaging area, so a target inside the field takes one hit, not one per spike.
                    var markerPayload = rings is not null && i > 0
                        ? a with { Damage = DamagePacket.Empty, Debuffs = [], HitDebuffs = [], Ground = null }
                        : a;
                    await PlaceMonsterMarker(player, id, m, markerPayload, strike, spots[i]);
                    for (int pulse = 1; pulse <= many.Pulses; pulse++)
                        await PlaceMonsterMarker(player, id, m, markerPayload,
                            strike with { Seconds = strike.Seconds + pulse * many.Pulse, MarkerArt = null, ImpactArt = null }, spots[i]);
                }
                return false;
            }
            if (a.Effect == ExpeditionEgg && m.Variety?.Row == 9290)
                await PlaceMonsterMarker(player, id, m, a with { Effect = ExpeditionEggBurst }, strike, areaAim, action, seq);
            else
                for (int cast = 0; cast <= repeats && (cast == 0 || await NextCast(cast)); cast++)
                    await PlaceMonsterMarker(player, id, m, a, strike, areaAim);
            if (a.Effect == MercenaryGreaterStormCallEffect)
            {
                var stormStats = GolemData.Skill(SkillsFor(player), MercenaryGreaterStormCallEffect, m.Level).Stats;
                foreach (var at in SpellCascadeAreas(player, MercenaryGreaterStormCallEffect, stormStats,
                    beamOrigin, areaAim, (int)Math.Round(a.AreaRadius)))
                    await PlaceMonsterMarker(player, id, m, a, strike, at);
            }
            return false;
        }
        if (a.Projectile is { } projectile)
        {
            if (wheelAttack && a.Effect == MonsterNativeCombatCues.BoulderThrow)
            {
                await SetMonsterStateAsync(player, id, m, MonsterNativeCombatCues.BoulderState, 0);
                if (!MonsterActionCurrent(player, id, m, action)) return false;
            }
            if (a.Effect == IgnaVaalFireball || a.Effect == IncaMinionProjectileSpiral
                || a.Effect == IncaMinionProjectileSpiral2)
            {
                LaunchMonsterFireballSpiral(player, id, m, a, projectile, action, beamAim, seq);
                return false;
            }
            if (a.Effect is AtlasBosses.AcceleratingProjectilesEffect or AtlasBosses.FragmentProjectilesEffect
                || a.Effect is AtlasBosses.BulletHellEffect or >= AtlasBosses.UberBulletHellFirst and <= AtlasBosses.UberBulletHellLast
                    && AtlasBosses.IsShaper(m.Variety))
            {
                ReleaseSharedVolley(player, id, m, a, projectile, action, beamAim, seq);
                return false;
            }
            // The shot leaves at the contact and flies; its hit lands when it reaches the player (Program.ProjectileHostile.cs).
            LaunchMonsterProjectile(player, id, m, a, projectile, action, projectileAim, sequence: seq);
            ReleaseBarrage(player, id, m, a, projectile, action, seq, seconds);
            return false;
        }
        // Unresolved actions still carry native counts on the actor. Simulate their hit without inventing
        // a second visible arrow. Resolved weapon shots took the server projectile path above.
        if (ShouldUseOrdinaryMonsterProjectileFlight(a))
        {
            var ordinary = OrdinaryMonsterProjectileInfo(player, m, a);
            LaunchMonsterProjectile(player, id, m, a with { Projectile = ordinary }, ordinary, action,
                projectileAim, sequence: seq, hideVisual: true);
            ReleaseBarrage(player, id, m, a with { Projectile = ordinary }, ordinary, action, seq, seconds, hideVisual: true);
            double landedNow = AreaTime(player);
            for (int cast = 1; cast <= repeats; cast++)
                LaunchMonsterProjectile(player, id, m, RepeatedCast(player, m, a, cast) with { Projectile = ordinary }, ordinary, action,
                    projectileAim, landedNow + cast * CastPeriod(player, seconds), sequence: seq, hideVisual: true);
            return false;
        }
        if (arcMinion is uint arcTarget)
        {
            bool reachedMinion = await SendMonsterAction(player, id, m, action, () =>
            {
                if (!player.Area.Monsters.TryGetValue(arcTarget, out var minion)
                    || !IsArcMinion(minion, id, a.ArcMinionVarietyHash)) return null;
                double now = AreaTime(player);
                if (Dist(m.Walk.Position(now), minion.Walk.Position(now)) > a.Range) return null;
                return InstanceProtocol.ActionHit(id, seq, arcTarget, kind: 0);
            }, ServerTrace.Combat ? $"monster 0x{id:x} arcs through minion 0x{arcTarget:x}" : null);
            if (reachedMinion)
                await MonsterContact(player, id, m, action, seq, a, hammerAim: null, arcMinion: arcTarget);
            return false;
        }
        if (a.IsDischarge)
        {
            if (MonsterKits.PrepareDischargeContactLocked(player, id, m, a) is not { } charged) return false;
            a = charged;
        }
        if (!area && a.Effect is (MercenaryGroundSlamEffect or MercenaryVaalGroundSlamEffect))
        {
            await RunMonsterGroundSlam(player, id, m, a, action, seq, beamOrigin, beamAim);
            return false;
        }
        if (actionType is IceCrashUse.Action or VaalGroundSlamAction or VaalGlacialHammerAction)
        {
            await MonsterSlamOrHammerContact(player, id, m, a, action, actionType, areaAim, seq);
            return false;
        }
        if (a.Effect == MercenarySlicingWind)
        {
            await MonsterAreaHit(player, id, m, a, action, beamAim,
                a.AreaRadius * m.Effects.AreaScaleFactor, seq, reaveFrom: beamOrigin);
            return false;
        }
        if (a.AreaRadius > 0 && !area)
        {
            if (a.Effect == MercenaryVaalReapEffect)
                a = a with { Ground = MercenaryVaalReapGround(player, m, a.AreaRadius * m.Effects.AreaScaleFactor) };
            if (a.Effect == BoarBanditReaveEffect)
            {
                int reaves = BoarReaveRepeats(SkillsFor(player), m.Level);
                double period = player.Connection.LockstepClient && LockstepCountdownFrames((float)seconds) is int frames
                    ? frames * (FrameMs / 1000d) : seconds;
                for (int hit = 0; hit <= reaves; hit++)
                {
                    if (hit > 0 && !await WaitMonsterActionTime(player, id, m, action,
                            startedAt + contactDelay + hit * period)) return false;
                    await MonsterAreaHit(player, id, m, a, action, areaAim, a.AreaRadius * m.Effects.AreaScaleFactor, seq,
                        reaveFrom: beamOrigin);
                }
                return false;
            }
            if (a.Effect is DwellerGroundSlamEffect or BossKits.BrutusGroundSlamEffect)
            {
                await RunMonsterGroundSlam(player, id, m, a, action, seq, beamOrigin, beamAim);
                return false;
            }
            if (a.Effect is int pulse && MonsterPulse.Applies(pulse))
            {
                new MonsterPulse(SkillsFor(player), m, pulse, areaAim).Release(player, id, m, a, seq, areaAim);
                return false;
            }
            if (MonsterCombos.GuardConeArrow(a.Effect))
            {
                var (origin, aim) = MonsterCombos.GuardConeCells(beamOrigin, beamAim, a.Release?.Point);
                double reach = a.AreaRadius * (100 + GeometryRadiusPercent(m.Effects)) / 100;
                await MonsterAreaHit(player, id, m, a, action, aim, reach, seq, pathFrom: origin);
                return false;
            }
            // GeometryAttack 38 disables area scaling (+0x45).
            double radius = a.Effect switch
            {
                BossKits.ThrusterEffect => a.AreaRadius,
                ArchitectBloodExplosion => BloodExplosionRadius(SkillsFor(player), m.Level, m.Effects),
                _ => a.AreaRadius * m.Effects.AreaScaleFactor,
            };
            if (a.Effect == ArchitectBloodExplosion && a.Ground is { } blood && blood.Radius != radius)
                a = a with { Ground = blood with { Radius = radius } };
            for (int cast = 0; cast <= repeats && (cast == 0 || await NextCast(cast)); cast++)
                await MonsterAreaHit(player, id, m, RepeatedCast(player, m, a, cast), action, areaAim, radius, seq, reaveFrom: null);
            if (a.Effect == FleshrendDesecrate)
                await DesecrateMonsterCorpses(player, id, m, FleshrendDesecrate, areaAim,
                    () => MonsterActionCurrent(player, id, m, action));
            return false;
        }
        if (area) { await MonsterAreaContact(player, id, m, a, action, areaRadius, seq); return false; }
        for (int cast = 0; cast <= repeats && (cast == 0 || await NextCast(cast)); cast++)
            await MonsterContact(player, id, m, action, seq, RepeatedCast(player, m, a, cast), hammerAim: null, strikeAim: beamAim);
        if (a.Summon is { KeepsAttack: true } attackSummon && MonsterActionCurrent(player, id, m, action))
            await MonsterSummon(player, id, m, attackSummon, summonAim);
        // A multi-strike skill's later hits land on the clip's later contact frames, within the same action.
        if (a.Hits > 1 && AttackClipOf(player, m, a, seq) is { } clip)
            for (int hit = 1; hit < a.Hits && clip.ContactFractionAt(hit) is double at; hit++)
            {
                if (!await WaitMonsterActionTime(player, id, m, action, startedAt + seconds * at)) return false;
                await MonsterContact(player, id, m, action, seq, a, hammerAim: null, strikeAim: beamAim);
            }
        return false;
    }

    static bool LandsOncePerCast(MonsterAttack a) => a is { Projectile: null, Summon: null, Trap: null, Storm: null, Use: null, ComboSteps: null }
        && !a.IsDischarge;

    // The extra casts of one use of a monster's area, contact or marker spell. Each lands where the use was aimed, as the
    // client draws it, at the same contact of its own cast.
    static int AreaSpellRepeats(Player player, SpawnedMonster m, MonsterAttack a)
    {
        if (a.Effect is not int effect || !LandsOncePerCast(a)) return 0;
        var catalog = SkillsFor(player);
        if (BossMoves.StrikeOf(catalog, effect, m.Level) is not null || MonsterPulse.Applies(effect)) return 0;
        var stats = GolemData.Skill(catalog, effect, m.Level).Stats;
        return BossMoves.AreaRepeats(catalog, effect, key => stats.GetValueOrDefault(key));
    }

    // ESTIMATED: linear in the repeat's index, as Greater Spell Echo's per-repeat stat (GreaterEchoHitMore).
    static MonsterAttack RepeatedCast(Player player, SpawnedMonster m, MonsterAttack a, int cast) =>
        cast > 0 && a.Effect is int effect && GolemData.Skill(SkillsFor(player), effect, m.Level).Stats
            .GetValueOrDefault(Stat.FireNovaDamagePlusPctPerRepeatFinal) is not 0 and var more
            ? a with { Damage = a.Damage.Scale(Math.Max(0, 1 + cast * (more / 100d))) } : a;

    // The length of one cast of a repeated skill on the client: whole frames on lockstep.
    static double CastPeriod(Player player, double seconds) =>
        player.Connection.LockstepClient && LockstepCountdownFrames((float)seconds) is int frames ? frames * (FrameMs / 1000d) : seconds;

    // A barrage (Merveil's Ice Spears) or a spell's repeats (BossMoves.BarrageOf): the rest follow from the same use,
    // each at where the player then stands, while the action is still the monster's.
    static void ReleaseBarrage(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        SkillCatalog.MonsterProjectileInfo projectile, int action, ushort sequence, double seconds, bool hideVisual = false)
    {
        if (a.Effect is not int effect
            || BossMoves.BarrageOf(SkillsFor(player), effect, m.Level, CastPeriod(player, seconds)) is not { } barrage) return;
        double releaseNow = AreaTime(player);
        m.BusyUntil = Math.Max(m.BusyUntil, releaseNow + (barrage.Count - 1) * barrage.Seconds + player.LockstepActionTail);
        for (int i = 1; i < barrage.Count; i++)
            LaunchMonsterProjectile(player, id, m, a, projectile, action, null, releaseNow + i * barrage.Seconds,
                sequence: sequence, turn: true, hideVisual: hideVisual);
    }

    internal static bool RetainsMonsterProjectileAim(SkillCatalog catalog, MonsterAttack attack) =>
        ShouldUseOrdinaryMonsterProjectileFlight(attack) || attack.Projectile is { Lobbed: false } shot
        && (attack.Effect == BossKits.BloodwingShieldThrow || shot.Variation > 0 || OrdinaryRangedAttack.IsWeaponShot(catalog, attack, shot));

    static bool IsArcMinion(SpawnedMonster minion, uint summoner, ushort varietyHash) =>
        minion is { Hostile: true, Dead: false, Life: > 0, WorldHidden: false }
        && minion.SummonerId == summoner && minion.Variety?.Hash16 == varietyHash;

    // Malachai P1's granted effects never fire the ordinary DefaultArrow fallback (live-gateway.log:1131):
    // 5014, 5015, 5146, 5167, 2140, 494, 5236, 5189, 5241, 5251 are his 3.29 kit.
    static bool IsMalachaiP1Effect(int effect) => effect is 5014 or 5015 or 5146 or 5167 or 2140 or 494 or 5236 or 5189 or 5241 or 5251;

    static bool ShouldUseOrdinaryMonsterProjectileFlight(MonsterAttack attack) =>
        attack.Ranged && attack.ArcMinionVarietyHash == 0 && attack.Effect != PietyArcEffect && attack.Projectile is null && attack.AreaRadius <= 0 && attack.Hits <= 1
        && attack.Summon is null && attack.Trap is null && attack.Strike is null && attack.Storm is null
        && !attack.NoContact && attack.Effect != MercenaryArcEffect && !(attack.Effect is int fx && IsMalachaiP1Effect(fx));

    // Resolve after skill shaping, before writing the actor record. An ordinary kit adds its rare modifiers
    // later in ApplyMods, while a single attack already has them at spawn.
    internal static MonsterAttack WithOrdinaryWeaponShot(Player player, MonsterCatalog.Variety variety, byte level,
        MonsterAttack attack, int extraProjectiles = 0)
    {
        if (!ShouldUseOrdinaryMonsterProjectileFlight(attack) || attack.Spell || attack.Scripted
            || attack.Use is not null || attack.ComboSteps is not null || attack.Effect is not int effect) return attack;
        var catalog = SkillsFor(player);
        if (OrdinaryRangedAttack.MonsterShot(catalog, variety, effect) is not { } shot) return attack;
        int count = BossKits.SkillProjectileCount(NativeMonsterSkillStats(catalog, effect, level)) + extraProjectiles;
        if (count != shot.Count) shot = shot with { Count = count };
        // A plain weapon keeps its stance contact. A variation names the clip that supplies the release point.
        return shot.AnimationKey is null ? attack with { Projectile = shot }
            : attack with { Projectile = shot, ReleaseEffect = effect, Release = MonsterReleaseFor(player, variety, effect, level, shot) };
    }

    static SkillCatalog.MonsterClipContact? CustomAnimationClip(Player player, SpawnedMonster m, MonsterAttack a, ushort sequence)
    {
        if (string.IsNullOrEmpty(a.AnimationKey) || m.Variety is not { } variety) return null;
        return StanceClipOf(player, m, a, sequence)
            ?? SkillsFor(player).MonsterContact(variety.Id, a.AnimationKey, sequence, a.Projectile?.FallbackAnimationKey);
    }

    static SkillCatalog.MonsterClipContact? AttackClipOf(Player player, SpawnedMonster m, MonsterAttack a, ushort sequence) =>
        string.IsNullOrEmpty(a.AnimationKey) ? StanceClipOf(player, m, a, sequence) : CustomAnimationClip(player, m, a, sequence);

    internal static double? CustomAnimationContact(Player player, SpawnedMonster m, MonsterAttack a, ushort seq) =>
        CustomAnimationClip(player, m, a, seq)?.ContactFraction;

    internal static double? ReleaseOrCustomContact(MonsterAttack a, double? customAnimContact) =>
        customAnimContact ?? a.Release?.Fraction;

    static SkillCatalog.MonsterProjectileInfo OrdinaryMonsterProjectileInfo(Player player, SpawnedMonster m, MonsterAttack a)
    {
        var skills = SkillsFor(player);
        int count = Math.Max(1, BossKits.SkillProjectileCount(NativeMonsterSkillStats(skills, a.Effect ?? -1, m.Level))
            + m.Mods.Effects.AdditionalProjectiles);
        if (a.Effect is int eff)
        {
            if (skills.MonsterProjectile(eff, includeWeaponAttacks: true) is { } native)
                return native with { Count = count };
            if (BossKits.ArtShot(skills, eff, m.Level) is { } artShot)
                return artShot with { Count = Math.Max(artShot.Count + m.Mods.Effects.AdditionalProjectiles, count) };
        }
        int speed = skills.Projectile(OrdinaryRangedAttack.Arrow)?.Speed is > 0 and var s ? s : 3260;
        return new(OrdinaryRangedAttack.Arrow, speed, Lobbed: false, 1.0)
        {
            Count = count,
        };
    }

    /// <summary>Animation.dat <c>SpellAreaOfEffect</c>, which a summoner's actor plays as it summons (the Immolator's
    /// <c>.act</c>: <c>spawn</c>, its doors opening and shutting).</summary>
    public const byte SummonAnimation = 22;
    const byte DwellerSummonAnimation = 62; // Animation.dat Taunt, assigned by EASDwellerSummon.
    internal static readonly string[] SummonAnimationFallbacks = ["SpellBuff", "Taunt"];

    internal static byte? ResolveMonsterSummonAnimation(SkillCatalog skills, string varietyId, byte preferredRow) =>
        skills.ResolveMonsterAnimation(varietyId, preferredRow, SummonAnimationFallbacks);

    internal const int MercenarySlicingWind = 5920;
    static async Task DeployShadeChains(Player player, uint id, SpawnedMonster boss, (int X, int Y) at)
    {
        const string art = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Grave_Trough/chain_rune.ao";
        const ushort buffRow = 1773;
        const int maxChains = 10, slowPerChain = -5, distancePerChain = 4;
        double radius = ClientTables.TableOrNull("ExecuteGEAL")?.Row(99)?.Int("__col5") ?? 14;
        var area = player.Area;
        bool Live() => CurrentGameWork && !player.LeavingArea && ReferenceEquals(player.Area, area)
            && MonsterPresent(player, id, boss) && boss.Life > 0;
        bool Eligible(Player peer) => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea && peer.PlayerLife > 0;
        if (!Live()) return;
        uint rune = player.TakeObjectId();
        var effect = new EffectObject(at.X, at.Y, art) { AnimatedFlags = 8 };
        await SendWorldCreate(player, rune, () => InstanceEntities.CreateObject(rune,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()), null, wake: true, awaitBirth: false);
        var grabbed = new HashSet<Player>();
        var bindings = new List<Task>();
        try
        {
            double until = AreaTime(player) + 3;
            while (Live() && AreaTime(player) < until)
            {
                foreach (var peer in AreaPlayers(player))
                    if (Eligible(peer) && !InGracePeriod(peer) && Dist(peer.Walk.Position(AreaTime(peer)), at) <= radius
                        && !HasPlayerDebuff(peer, buffRow) && grabbed.Add(peer))
                        bindings.Add(Bind(peer));
                await AreaDelay(player, .05);
            }
        }
        finally
        {
            if (ReferenceEquals(player.Area, area)) await SendWorldRemoval(player, rune, null);
        }
        await Task.WhenAll(bindings);

        async Task Bind(Player peer)
        {
            object holder = new();
            var last = peer.Walk.Position(AreaTime(peer));
            double moved = 0;
            int oldCount = 0;
            try
            {
                while (Live() && Eligible(peer))
                {
                    var now = peer.Walk.Position(AreaTime(peer));
                    moved += Dist(last, now);
                    last = now;
                    int remaining = Math.Max(0, maxChains - (int)(moved / distancePerChain));
                    if (remaining == 0) break;
                    if (remaining != oldCount)
                    {
                        await HoldPlayerDebuff(peer, holder, buffRow, id, new Dictionary<uint, int>
                        {
                            [Stat.GraspingVinesMovementSpeedPlusPctFinal] = slowPerChain * remaining,
                            [Stat.YourTravelSkillsAreDisabled] = 1,
                        });
                        oldCount = remaining;
                    }
                    await AreaDelay(peer, .05);
                }
            }
            finally
            {
                await ReleasePlayerDebuff(peer, holder);
            }
        }
    }

    static void ReleaseIceSaplingPrison(Player player, uint id, SpawnedMonster monster, MonsterCatalog.Variety variety,
        MonsterAttack cast, int action, ushort sequence, (int X, int Y) origin, (int X, int Y) aim)
    {
        var skills = SkillsFor(player);
        if (ClientTables.TableOrNull("GeometryTrigger")?.Row(219) is not { } trigger
            || trigger.Int("GrantedEffect") != 1863
            || skills.Projectile("Metadata/Projectiles/IceSaplingIcePrisonSpike") is not { } spike) return;
        var shot = new SkillCatalog.MonsterProjectileInfo(spike.Id, spike.Speed, false,
            skills.ProjectileContactCells(spike.Id) ?? 2);
        int count = Math.Clamp(trigger.Int("__col11"), 2, 20);
        double radius = Math.Max(1, trigger.Int("__col8"));
        double sweep = trigger.Int("__col12") * Math.PI / 180;
        double facing = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X) + Math.PI;
        var raw = BossKits.AttackFor(player, variety, monster.Level, 1863, cast.SkillId);
        var payload = raw with
        {
            Effect = 1863, Ranged = true, Range = radius, Projectile = shot,
            Damage = monster.Effects.Hit(raw.Damage, monster.Level, raw.SkillPhysicalToCold),
        };
        var sources = new HashSet<(int, int)>();
        for (int index = 0; index < count; index++)
        {
            double turn = facing + sweep * (index / (double)(count - 1) - .5);
            var from = CampaignBossHelpers.RingSpot(player, aim, turn, radius);
            if (from == aim || !sources.Add(from)) continue;
            LaunchMonsterProjectile(player, id, monster, payload, shot, action, orderedAim: aim,
                sequence: sequence, releasedFrom: from);
        }
    }

    static async Task ReleaseShadeCoffin(Player player, uint id, SpawnedMonster monster, MonsterCatalog.Variety variety,
        MonsterAttack cast, (int X, int Y) origin, (int X, int Y) aim)
    {
        const string artRoot = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Grave_Trough/";
        if (cast.Effect is not int effect || ClientTables.TableOrNull("MoveDaemon")?.Row(68 + effect - 8628) is not { } rule)
            return;
        var (dx, dy) = GroundSlamWave.Direction(origin, aim);
        double offset = rule.Int("__col4"), lane = rule.Int("__col8");
        (int X, int Y) Step(double side) => ((int)Math.Round(aim.X + lane * dx - side * dy),
            (int)Math.Round(aim.Y + lane * dy + side * dx));
        var from = Step(offset);
        var to = Step(-offset);
        double duration = Math.Max(.1, rule.Int("__col12") / 1000d);
        var direction = GroundSlamWave.Direction(from, to);
        var area = player.Area;
        bool Present() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, monster);
        uint visual = player.TakeObjectId();
        var coffin = new EffectObject(from.X, from.Y, artRoot + "coffin_blast.ao")
            { Rotation = (float)Math.Atan2(direction.Y, direction.X), Flags0 = EffectObject.FixedRotation, AnimatedFlags = 8 };
        await SendWorldCreate(player, visual, () => InstanceEntities.CreateObject(visual,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), coffin.Blob()), null, wake: true, awaitBirth: false);
        await SendWorldRecord(player, visual, InstanceProtocol.MoveTo(visual, to.X, to.Y, (float)duration, 0x7fffffff),
            "Restless Shade coffin sweep");
        var push = BossKits.AttackFor(player, variety, monster.Level, 7224, cast.SkillId) with
        {
            Effect = 7224, Projectile = null,
            KnockbackDirection = direction,
        };
        var geometry = ClientTables.TableOrNull("GeometryAttack")?.Row(669);
        double radius = (geometry?.Int("__col6") ?? 14) * monster.Effects.AreaScaleFactor;
        double delay = (geometry?.Int("__col26") ?? 1300) / 1000d;
        var blast = BossKits.AttackFor(player, variety, monster.Level, 7239, cast.SkillId) with
            { Effect = 7239, Projectile = null, AreaRadius = radius };
        await PlaceMonsterMarker(player, id, monster, blast, new(duration + delay, null, artRoot + "coffin_spawn.ao", 1, false), to);
        var contacts = new ConcurrentDictionary<uint, byte>();
        int steps = Math.Max(1, (int)Math.Ceiling(duration / .075));
        for (int step = 1; step <= steps; step++)
        {
            double fraction = step / (double)steps;
            var point = ((int)Math.Round(from.X + (to.X - from.X) * fraction),
                (int)Math.Round(from.Y + (to.Y - from.Y) * fraction));
            var previous = ((int)Math.Round(from.X + (to.X - from.X) * (step - 1d) / steps),
                (int)Math.Round(from.Y + (to.Y - from.Y) * (step - 1d) / steps));
            SendAfter(player, fraction * duration, async () =>
            {
                if (!Present()) return;
                await Task.WhenAll(AreaPlayers(player).Select(peer => ArenaHazards.Hit(peer, id, monster, push,
                    target => KitavaActTen.LineDistance(target, previous, point) <= 5, Present,
                    minionFactor: 1, actorSource: true, affectsMinions: true, contact: target => contacts.TryAdd(target, 0))));
            });
        }
        SendAfter(player, duration, () => ReferenceEquals(player.Area, area)
            ? SendWorldRemoval(player, visual, null) : Task.CompletedTask);
    }

    static async Task PlaceIceSaplingRunes(Player player, uint id, SpawnedMonster monster, MonsterCatalog.Variety variety,
        MonsterAttack cast, (int X, int Y) aim)
    {
        const string artRoot = "Metadata/Effects/Spells/monsters_effects/forbidden_woods/ice_sapling_trio/";
        const double detonation = 2, aftershockDelay = .5;
        int count = Math.Clamp(ClientTables.TableOrNull("SpawnObject")?.Row(73)?.Int("__col3") ?? 4, 1, 12);
        var geometry = ClientTables.TableOrNull("GeometryAttack");
        double scale = monster.Effects.AreaScaleFactor;
        var burst = BossKits.AttackFor(player, variety, monster.Level, 7234, cast.SkillId) with
            { Effect = 7234, Projectile = null, AreaRadius = (geometry?.Row(666)?.Int("__col6") ?? 20) * scale };
        var aftershock = BossKits.AttackFor(player, variety, monster.Level, 11773, cast.SkillId) with
            { Effect = 11773, Projectile = null, AreaRadius = (geometry?.Row(700)?.Int("__col6") ?? 36) * scale };
        var candidates = BossMoves.StrikeSpots(aim, count * 2, 23, AreaRng(player), player.Layout, player.Barrier);
        foreach (var spot in candidates.Prepend(aim).Distinct().Take(count))
        {
            await PlaceMonsterMarker(player, id, monster, burst,
                new(detonation, artRoot + "iceRune.ao", artRoot + "iceRuneExplode.ao", 1, false), spot);
            await PlaceMonsterMarker(player, id, monster, aftershock,
                new(detonation + aftershockDelay, null, null, 0, false), spot);
        }
    }

    internal const int DwellerGroundSlamEffect = 12112;
    internal const int MercenaryGroundSlamEffect = 9569, MercenaryVaalGroundSlamEffect = 9580;

    static Task RunMonsterGroundSlam(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        ushort sequence, (int X, int Y) origin, (int X, int Y) aim)
    {
        double releasedAt = AreaTime(player);
        var primary = ResolveMonsterGroundSlam(player, id, monster, attack, action, sequence, origin, aim, releasedAt);
        if (!attack.AreaHitsAllPlayers) return primary;

        var area = player.Area;
        return Task.WhenAll(AreaPlayers(player).Where(peer => !ReferenceEquals(peer, player)
                && ReferenceEquals(peer.Area, area) && monster.CanFight(peer) && peer.Connection.PlayerSent)
            .Select(peer => peer.PlayerUpdatesState is PlayerUpdatesState updates
                ? AsPlayer(peer, updates, () => ResolveMonsterGroundSlam(peer, id, monster, attack, action, sequence, origin, aim, releasedAt))
                : Task.CompletedTask)
            .Append(primary));
    }

    static async Task ResolveMonsterGroundSlam(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        ushort sequence, (int X, int Y) origin, (int X, int Y) aim, double releasedAt)
    {
        var stats = NativeMonsterSkillStats(SkillsFor(player), attack.Effect ?? DwellerGroundSlamEffect, monster.Level);
        int Get(uint key) => NativeMonsterStat(stats, key);
        int radius = (int)Math.Round(attack.AreaRadius * monster.Effects.AreaScaleFactor);
        bool vaal = attack.Effect == MercenaryVaalGroundSlamEffect;
        double length = vaal ? radius : GroundSlamWave.Length(radius, Get(Stat.ActiveSkillBaseRadiusPlus));
        if (length <= 0) return;
        double halfAngle = GroundSlamWave.HalfAngle(Get);
        var dir = GroundSlamWave.Direction(origin, aim);
        int closeBonus = Get(Stat.GroundslamDamageToCloseTargetsPlusPctFinal);
        double reached = -1;
        bool hitPlayer = false;
        HashSet<uint> hitAllies = [];
        while (reached < length && MonsterActionCurrent(player, id, monster, action))
        {
            MonsterHitOutcome? outcome = null;
            await SendMonsterAction(player, id, monster, action, () =>
            {
                double now = AreaTime(player);
                double speed = vaal ? length / GroundSlamWave.VaalTravelSeconds : GroundSlamWave.CellsPerSecond;
                double front = Math.Clamp((now - releasedAt) * speed, 0, length);
                bool Contact((int X, int Y) at, out MonsterAttack hit)
                {
                    double distance = Dist(origin, at);
                    hit = attack;
                    if (distance <= reached || distance > front
                        || !vaal && !GroundSlamWave.Covers(dir, origin, at, halfAngle, front)) return false;
                    hit = attack with { Damage = attack.Damage.Scale(GroundSlamWave.CloseHitMultiplier(distance, length, closeBonus)) };
                    return true;
                }
                if (!InGracePeriod(player))
                {
                    foreach (var golem in player.Golems.All.Values.Concat(player.Reservations.Fighters.Values).ToArray())
                        if (!golem.Monster.Dead && !hitAllies.Contains(golem.Id) && Contact(golem.Monster.Walk.Position(now), out var hit))
                        {
                            hitAllies.Add(golem.Id);
                            GolemTakeHitLocked(player, golem, id, monster, hit, now, area: true);
                        }
                    if (player.Companion is { } comp && CompanionAliveInArea(player, comp) && !hitAllies.Contains(comp.EntityId)
                        && Contact(comp.Monster.Walk.Position(now), out var allyHit))
                    {
                        hitAllies.Add(comp.EntityId);
                        CompanionTakeEnemyHitLocked(player, comp, id, monster, allyHit, now, area: true);
                    }
                    var here = player.Walk.Position(now);
                    if (!hitPlayer && Contact(here, out var playerHit))
                    {
                        hitPlayer = true;
                        outcome = CommitMonsterHitLocked(player, id, monster, playerHit, now, here, origin, checkRange: false, sequence: sequence);
                    }
                }
                reached = front;
                return outcome?.HitPacket;
            });
            if (outcome is not null) await PresentMonsterHit(player, id, outcome);
            if (reached < length) await AreaWait(PlayerUpdateRole.MonsterAction, FrameMs);
        }
    }

    /// <summary>How many of its monsters a summoner keeps alive at once when its skill names no limit (our number: the
    /// SummonSpecificMonsters data has no cap; the original's Immolators keep bringing skeletons while the player is near).</summary>
    public const int MaxSummoned = 5;

    // In the area's frame: whether a monster's summoning skill may be used now (off cooldown and, for a skill with no
    // limit of its own, fewer than MaxSummoned of its monsters alive; one with a limit retires its oldest instead);
    // any other attack may.
    public static bool SummonReadyLocked(Player player, uint id, SpawnedMonster m, MonsterAttack a, double now) =>
        SummonReadyLocked(player, id, m, a, now, cachedAreaLists: false);

    internal static bool SummonReadyLocked(Player player, uint id, SpawnedMonster m, MonsterAttack a, double now, bool cachedAreaLists)
    {
        if (a.Summon is null) return true;
        if (a.Effect == ParasiteTreeSummonEffect && ParasiteTreeFor(player, m.Walk.Position(now), a.Range) is null) return false;
        if (m.Kit.Count == 0 && now < m.SummonReadyAt) return false;
        if (a.Summon.Limit > 0) return true;
        return LivingSummonsLocked(player, id, a.Summon, cachedAreaLists) < MaxSummoned;
    }

    // Match the per-cast ceiling used for spectre summons, including formations expanded at cast time.
    internal const int MaxMonsterSummonsPerCast = 200;

    internal static SkillCatalog.MonsterSummonInfo ResolveMonsterSummon(Player player, SpawnedMonster summoner,
        SkillCatalog.MonsterSummonInfo summon)
    {
        if (summon.Effect < 0) return summon;
        int limit = (int)Math.Clamp((long)summon.Limit + summoner.Effects[Stat.NumberOfAdditionalTotemsAllowed], 1, MaxMonsterSummonsPerCast);
        int variety = summon.Variety;
        if (summoner.Effects[Stat.TotemArtVariation] is > 0 and var skin
            && MonsterTotemOf(SkillsFor(player), summon.Effect, summoner.Level, skin) is { } skinned)
            variety = skinned.Variety;
        return summon with { Variety = variety, Limit = limit, Count = summon.FillTotemFormation ? limit : Math.Min(summon.Count, limit) };
    }

    // A summoning skill's contact: its monsters (normal, at the summoner's level) where the skill puts them, its offset
    // ahead of the summoner towards the player (summon_specific_monsters_in_front_offset); hostile, as their summoner's,
    // and giving no experience or items when the skill says so.
    public static Task MonsterSummon(Player player, uint id,
        SpawnedMonster m, SkillCatalog.MonsterSummonInfo summon, (int X, int Y)? aim = null) =>
        MonsterSummon(player, id, m, summon, aim, null);

    internal static async Task MonsterSummon(Player player, uint id,
        SpawnedMonster m, SkillCatalog.MonsterSummonInfo summon, (int X, int Y)? aim,
        Func<uint, (int X, int Y), Task>? onSpawn, bool exactAim = false)
    {
        summon = ResolveMonsterSummon(player, m, summon);
        if (m.Variety?.Row == 6869 && summon.Variety == 6962)
            summon = summon with { Variety = 6962 + AreaRng(player).Next(3) };
        if (Monsters.Find(summon.Variety) is not { Supported: true } variety)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({m.Label}) summons MonsterVarieties row {summon.Variety}: it cannot be created");
            return;
        }
        (int X, int Y) at;
        if (!MonsterSummonerCurrentLocked(player, id, m)) return;
        List<uint> surplus;
        double expires;
        double now = AreaTime(player);
        var (from, playerAt) = (m.Walk.Position(now), player.Walk.Position(now));
        double dx = playerAt.X - from.X, dy = playerAt.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy), ahead = summon.Offset / WorldUnits.PerCell;
        at = aim is { } landing ? (exactAim ? landing : player.Layout.Near(landing)) : summon.AtTarget ? player.Layout.Near(playerAt)
            : length < 1 ? from : ((int)Math.Round(from.X + dx / length * ahead), (int)Math.Round(from.Y + dy / length * ahead));
        surplus = SurplusMinionsLocked(player, id, summon, summon.Count);
        expires = now + summon.Lifetime;
        if (surplus.Count > 0) await RetireSummonedMonsters(player, surplus, "makes room for a newer one");
        // A body summoned for a skill (a totem) holds that skill alone, as its kit's slot 0x4000, and acts with it.
        var acts = summon.Effect >= 0 ? BossKits.BodyAttack(player, variety, m.Level, summon.Effect, 0x4000) : null;
        if (summon.Effect >= 0 && acts is null) return;
        IReadOnlyList<GrantedSkill>? skills = acts is null ? null
            : BossKits.SkillsOf(player, variety, m.Level, [new MonsterKitSkill(summon.Effect, acts, 0)]);
        IReadOnlyList<MonsterKitSkill>? doubleKit = null;
        IReadOnlyList<VisibleItem>? doubleLooks = null;
        if (summon.Variety == MercenaryDoubleVariety)
        {
            var melee = BossKits.AttackFor(player, variety, m.Level, DoubleMeleeEffect, 0x4000);
            if (m.Kit.FirstOrDefault(k => k.Effect == MercenaryDoubleStrike)?.Attack is { } ownerAttack)
            {
                int bleed = Math.Max(ownerAttack.BleedChanceOnHitPct, NativeMonsterStat(
                    NativeMonsterSkillStats(SkillsFor(player), MercenaryDoubleStrike, m.Level), Stat.BleedOnHitWithAttacksPct));
                melee = melee with
                {
                    Effect = DoubleMeleeEffect,
                    Damage = WithFightDamage(m, ownerAttack.Damage),
                    Ailments = ownerAttack.Ailments,
                    BleedChanceOnHitPct = bleed,
                    AlwaysBleedsOnHit = ownerAttack.AlwaysBleedsOnHit,
                    SkillPhysicalToFire = 0, SkillPhysicalToCold = 0, SkillPhysicalToLightning = 0,
                };
            }
            doubleKit = [new(DoubleMeleeEffect, melee, 0)];
            if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                doubleLooks = origin.Object.Equipped;
        }
        var holyRelic = summon.Variety == MercenaryHolyRelicVariety ? MercenaryRelicNovaAttack(player, variety, m.Level) : null;
        if (holyRelic is not null)
            skills = BossKits.SkillsOf(player, variety, m.Level, [new MonsterKitSkill(MercenaryRelicNova, holyRelic, 0)]);
        var falling = summon.FallsOnSpawn ? FallingMercenaryZombieAttack(player, variety, m.Level) : null;
        if (falling is not null)
            skills = BossKits.SkillsOf(player, variety, m.Level, [new MonsterKitSkill(FallingMercenaryZombieImpact, falling, 0)]);
        var modifiers = EssenceSummonModifiers(variety);
        if (summon.DamageMorePct != 0)
        {
            modifiers ??= MonsterModSet.None;
            modifiers = modifiers with { Effects = modifiers.Effects.Plus(Stat.ActiveSkillMinionDamagePlusPctFinal, summon.DamageMorePct) };
        }
        if (summon.ActorScalePct != 0)
        {
            modifiers ??= MonsterModSet.None;
            modifiers = modifiers with { Effects = modifiers.Effects.Plus(Stat.BaseActorScalePlusPct, summon.ActorScalePct) };
        }
        if (summon.Effect >= 0 && m.Effects[Stat.TotemLifePlusPct] is int life and not 0)
        {
            modifiers ??= MonsterModSet.None;
            modifiers = modifiers with { Effects = modifiers.Effects.Plus(Stat.MaximumLifePlusPct, life) };
        }
        bool decoy = summon.Effect == MercenaryDecoyTotemEffect;
        bool rejuvenation = summon.Effect == MonsterRejuvenationTotemEffect;
        if (rejuvenation)
        {
            modifiers ??= MonsterModSet.None;
            modifiers = modifiers with { Effects = modifiers.Effects.Plus(Stat.MaximumLifePlusPct,
                GolemData.Skill(SkillsFor(player), summon.Effect, m.Level)
                    .Stats.GetValueOrDefault(Stat.TotemLifePlusPct)) };
        }
        if (decoy) summon = summon with { DiesWithParent = true, DiesWhenParentDeleted = true };
        bool skitterbots = summon.Variety == MercenaryChillingSkitterbot && summon.Groups is not null;
        if (skitterbots)
        {
            var catalog = SkillsFor(player);
            int movement = ActorScale.Saturate((long)GolemData.Skill(catalog, MercenarySummonSkitterbots, m.Level)
                .Stats.GetValueOrDefault(Stat.MinionMovementSpeedPlusPct) + m.Effects[Stat.MinionMovementSpeedPlusPct]);
            modifiers ??= MonsterModSet.None;
            modifiers = modifiers with { Effects = modifiers.Effects.Plus(Stat.BaseMovementVelocityPlusPct, movement) };
            if (catalog.FindByRow(0x4000, MercenarySkitterbotDetonate, 1, []) is not { } detonate) return;
            skills = [detonate];
        }
        int created = 0;
        bool ringBallista = summon.Effect == MercenaryRingBallista;
        double formationRadius = ringBallista ? (summon.Count + 1d) * GolemData.Skill(SkillsFor(player), summon.Effect, m.Level)
            .Stats.GetValueOrDefault(Stat.TotemFormationRadiusOverride) : 0;
        double angle = ringBallista || summon.PlacementRadiusPercent.HasValue ? AreaRng(player).NextDouble() * Math.Tau : 0;
        var member = variety;
        for (int k = 0; k < summon.Count; k++)
        {
            if (summon.Groups is { } groups)
            {
                int index = k;
                int row = -1;
                foreach (var group in groups)
                {
                    if (index < group.Count)
                    {
                        row = group.Varieties[AreaRng(player).Next(group.Varieties.Length)];
                        break;
                    }
                    index -= group.Count;
                }
                if (Monsters.Find(row) is not { Supported: true } selected) continue;
                member = selected;
            }
            var spot = at;
            if (ringBallista)
                spot = MercenaryBallistaSpot(player, at, formationRadius, angle + k * Math.Tau / summon.Count, member.ObjectSize);
            else if (summon.Count > 1 && summon.PlacementRadiusPercent is int radiusPct)
            {
                const double baseRadius = 20;
                double radius = baseRadius * Math.Max(0, 1 + radiusPct / 100d);
                double bearing = angle + k * Math.Tau / summon.Count;
                var candidate = ((int)Math.Round(at.X + radius * Math.Cos(bearing)),
                    (int)Math.Round(at.Y + radius * Math.Sin(bearing)));
                if (player.Layout.WalkableFor(candidate.Item1, candidate.Item2, 0) && !player.Barrier.Contains(candidate))
                    spot = candidate;
            }
            if (skitterbots)
            {
                uint botId = await SpawnMonster(player, member, m.Level, MonsterRarity.Normal, spot.X, spot.Y,
                    alone: true, scripted: true, nonBlocking: true, extraMods: modifiers, ownedSkills: skills,
                    extraStats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1)],
                    ownedAdmission: () => MonsterSummonerCurrentLocked(player, id, m) && EssenceSummonCanSpawnLocked(player, id, member),
                    owned: (key, bot) =>
                    {
                        RegisterMonsterSummonLocked(bot, id, m, summon);
                        bot.ExpiresAt = expires;
                        RegisterMercenarySkitterbot(player, id, m, key, bot);
                    });
                if (botId != 0) created++;
                continue;
            }
            var spawnedAt = spot;
            bool stormDaemon = member.Id == MaelstromCellStormDaemon;
            bool hurricane = IsIncursionHurricane(member.Row);
            bool healing = member.Row == 2634 && m.Variety?.GrantedEffects?.Contains(ArchitectTotems) == true;
            SpawnedMonster? summonBody = null;
            uint spawnedId = await SpawnPackMonster(0, player, member, m.Level, MonsterRarity.Normal,
                spot.X, spot.Y, alone: true,
                placement: (exactAim || summon.Count > 1 && summon.PlacementRadiusPercent.HasValue)
                    && player.Layout.WalkableFor(spot.X, spot.Y, 0) && !player.Barrier.Contains(spot)
                    ? MonsterPlacement.Established : MonsterPlacement.Proposed,
                extraMods: modifiers,
                extraStats: stormDaemon ? [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1)] : null,
                ownedSkills: skills, ownedLooks: doubleLooks, ownedKit: doubleKit,
                shape: member.Row == EmpireBannerVariety ? body => body with { StateMachine = body.StateMachine?.Set("banner_state", 1) } : null,
                scripted: decoy || rejuvenation || ringBallista || holyRelic is not null || falling is not null
                    || healing
                    || hurricane || stormDaemon || member.Row == EmpireBannerVariety,
                unrisen: falling is not null || summon.ActorScalePct != 0 || stormDaemon ? false : null,
                nonBlocking: holyRelic is not null || falling is not null || hurricane || stormDaemon,
                instanceOwned: hurricane || healing || stormDaemon,
                extraKit: holyRelic is not null || summon.Effect >= 0 || stormDaemon
                    || IsChasingSuicideMonster(member.Id) ? null : BossKits.SummonKit(player, member, m.Level),
                ownedAdmission: () => MonsterSummonerCurrentLocked(player, id, m) && EssenceSummonCanSpawnLocked(player, id, member),
                // At admission: a buried body gets no owned callback, and may rise before this call returns.
                onAdmission: (_, summoned) =>
                {
                    RegisterMonsterSummonLocked(summoned, id, m, summon);
                    summoned.ExpiresAt = expires;
                },
                owned: (spawnedId, summoned) =>
                {
                    RegisterProtectorTotemLocked(player, m, id, summoned, spawnedId, summon);
                    if (summon.Effect == MercenaryHolyFlameTotem && summoned.Hostile)
                        PlaceMonsterHolyFlameGroundLocked(player, summoned);
                    if (acts is not null) summoned.Attack = acts;
                    if (stormDaemon)
                    {
                        // Left out of MonstersNear (NonTargetable: orbs, curses, minions), takes no damage,
                        // not counted as left.
                        summoned.NonTargetable = summoned.ProjectileUntargetable = true;
                        summoned.DamageImmune = summoned.ExcludedFromRemaining = true;
                        summoned.Attack = null;
                    }
                    spawnedAt = summoned.Walk.Position(now);
                    if (ringBallista || falling is not null || hurricane || healing || stormDaemon)
                        summonBody = summoned;
                    if (decoy && acts is not null) RegisterMercenaryDecoyLocked(player.Area, spawnedId, summoned, acts);
                    if (rejuvenation) RegisterMonsterRejuvenationTotemLocked(player, spawnedId, summoned);
                    if (holyRelic is not null)
                        RegisterMercenaryRelicLocked(player, m, spawnedId, summoned, holyRelic);
                });
            if (spawnedId == 0) continue;
            created++;
            if (summonBody is not null)
            {
                if (ringBallista && acts?.Projectile is { } bolt)
                    StartMercenaryRingBallista(player, spawnedId, summonBody, acts, bolt, at);
                else if (falling is not null) StartFallingMercenaryZombie(player, spawnedId, summonBody, falling);
                else if (stormDaemon) StartMaelstromCellStorm(player, spawnedId, summonBody, member);
                else if (healing) StartArchitectHealingBeam(player, spawnedId, summonBody, id, m);
                else await StartIncursionHurricane(player, spawnedId, summonBody, member, spawnedAt, aim ?? playerAt);
            }
            if (onSpawn is not null) await onSpawn(spawnedId, spawnedAt);
        }
        string label = summon.Groups is null ? variety.Name : "army members";
        Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({m.Label}) summons {created}/{summon.Count} {label} at ({at.X}, {at.Y})");
        // Doubt's spiders land with their mortar burst; the essence's own landing art for the variety.
        if (created > 0) MapEssences.OnSummonSpawned(player, variety.Id, at);
    }

    /// <summary>Piety, the Abomination's rotating 360-degree beam (<c>PietyCorruptedLightningBeam</c>): aims at the
    /// player's cell on cast, then sweeps −900° (2.5 clockwise turns) across the active window of its 11.2 s cast at
    /// 120-cell reach and 0.33 s per-target hit cooldown (3.29.3c client RE: 0x141b491a0, 0x141b49320, 0x141b4960d,
    /// 0x141b4974d).</summary>
    public static async Task RunPietyBeam(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, int action, ushort sequence, double startedAt, double seconds,
        (int X, int Y) origin, (int X, int Y) aim)
    {
        const double WindupFraction = 0.14, EndFraction = 0.89, SweepRadians = -5 * Math.PI,
            Length = 120, HalfWidth = 4.5, HitCooldown = 0.33, MinionDamageFactor = 0.45;
        double sweepStart = startedAt + seconds * WindupFraction,
            sweepEnd = startedAt + seconds * EndFraction;
        if (!await WaitMonsterActionTime(player, id, m, action, sweepStart)) return;
        double startAngle = aim == origin ? 0 : Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        double prevAngle = startAngle, nextPlayerHit = double.NegativeInfinity;
        MonsterAttack? minionAttack = null;
        Dictionary<uint, double>? nextMinionHit = null;
        while (MonsterActionCurrent(player, id, m, action))
        {
            double now;
            bool paused, frozen, shouldHitPlayer = false, minionHit = false;
            double angle = prevAngle;
            paused = player.Paused;
            now = Math.Max(ProjectileWorldTime(player), AreaTime(player));
            frozen = MonsterActionFactor(m, now) == 0;
            if (!paused && !frozen && now < sweepEnd)
            {
                double t = Math.Clamp((now - sweepStart) / Math.Max(0.01, sweepEnd - sweepStart), 0, 1);
                angle = startAngle + SweepRadians * t;
                bool protectedByGrace = InGracePeriod(player) || MonsterAsleep(player, id);
                if (!protectedByGrace && (player.Golems.All.Count + player.Reservations.Fighters.Count + player.Summons.Fighters.Count > 0
                    || player.Companion is not null))
                {
                    minionAttack ??= a with { Damage = a.Damage.Scale(MinionDamageFactor) };
                    foreach (var golem in player.Golems.All.Values.Concat(player.Reservations.Fighters.Values).Concat(player.Summons.Fighters.Values).ToArray())
                    {
                        if (golem.Monster.Dead || golem.Monster.Life == 0) continue;
                        nextMinionHit ??= [];
                        if (now < nextMinionHit.GetValueOrDefault(golem.Id, double.NegativeInfinity)) continue;
                        if (!InSweptBeam(origin, golem.Monster.Walk.Position(now), prevAngle, angle, Length, HalfWidth)) continue;
                        nextMinionHit[golem.Id] = now + HitCooldown;
                        if (GolemTakeHitLocked(player, golem, id, m, minionAttack, now, area: true)) minionHit = true;
                    }
                    if (player.Companion is { } comp && CompanionAliveInArea(player, comp))
                    {
                        nextMinionHit ??= [];
                        if (now >= nextMinionHit.GetValueOrDefault(comp.EntityId, double.NegativeInfinity)
                            && InSweptBeam(origin, comp.Monster.Walk.Position(now), prevAngle, angle, Length, HalfWidth))
                        {
                            nextMinionHit[comp.EntityId] = now + HitCooldown;
                            if (CompanionTakeEnemyHitLocked(player, comp, id, m, minionAttack, now, area: true)) minionHit = true;
                        }
                    }
                }
                if (!protectedByGrace && DarkEffigies.TryGetValue(player, out var effigy)
                    && (nextMinionHit is null || now >= nextMinionHit.GetValueOrDefault(effigy.Id, double.NegativeInfinity))
                    && InSweptBeam(origin, effigy.Body.Walk.Position(now), prevAngle, angle, Length, HalfWidth)
                    && DarkEffigyEnemyHitLocked(effigy, id, m, a, now))
                {
                    nextMinionHit ??= [];
                    nextMinionHit[effigy.Id] = now + HitCooldown;
                    minionHit = true;
                }
                if (!protectedByGrace && now >= nextPlayerHit && InSweptBeam(origin, player.Walk.Position(now), prevAngle, angle, Length, HalfWidth))
                    shouldHitPlayer = true;
            }
            if (frozen) return;
            if (paused) { await AreaWait(PlayerUpdateRole.MonsterAction, 50); continue; }
            if (now >= sweepEnd) return;
            if (minionHit) await PublishMinionOutcomes(player);
            if (shouldHitPlayer)
            {
                MonsterHitOutcome? outcome = null;
                double hitFrom = prevAngle, hitTo = angle;
                if (await SendMonsterAction(player, id, m, action, () =>
                {
                    if (InGracePeriod(player) || MonsterAsleep(player, id)) return null;
                    double hitNow = Math.Max(ProjectileWorldTime(player), AreaTime(player));
                    if (hitNow >= sweepEnd || MonsterActionFactor(m, hitNow) == 0 || hitNow < nextPlayerHit) return null;
                    var here = player.Walk.Position(hitNow);
                    if (!InSweptBeam(origin, here, hitFrom, hitTo, Length, HalfWidth)) return null;
                    nextPlayerHit = hitNow + HitCooldown;
                    outcome = CommitMonsterHitLocked(player, id, m, a, hitNow, here, origin, checkRange: false, sequence: sequence, areaHit: true);
                    return outcome?.HitPacket;
                }, $"0x01af monster 0x{id:x} ({m.Label}) beam hit on the player") && outcome is not null)
                    await PresentMonsterHit(player, id, outcome);
            }
            prevAngle = angle;
            await AreaWait(PlayerUpdateRole.MonsterAction, 50);
        }
    }

    static bool InSweptBeam((int X, int Y) origin, (int X, int Y) target, double fromAngle, double toAngle, double length, double halfWidth)
    {
        double dx = target.X - origin.X, dy = target.Y - origin.Y;
        double dist2 = dx * dx + dy * dy;
        if (dist2 > (length + halfWidth) * (length + halfWidth)) return false;
        if (dist2 <= halfWidth * halfWidth) return true;
        // Check distance to the current beam ray, plus whether the target's bearing fell inside the angular wedge
        // swept since the previous tick (fromAngle >= toAngle because SweepRadians is negative).
        double cos = Math.Cos(toAngle), sin = Math.Sin(toAngle);
        double proj = Math.Clamp(dx * cos + dy * sin, 0, length);
        double px = dx - proj * cos, py = dy - proj * sin;
        if (px * px + py * py <= halfWidth * halfWidth) return true;
        double sweep = Math.Abs(toAngle - fromAngle);
        if (sweep <= 1e-6) return false;
        double bearing = Math.Atan2(dy, dx);
        double delta = (fromAngle - bearing) % (2 * Math.PI);
        if (delta < 0) delta += 2 * Math.PI;
        return delta <= sweep && dist2 <= length * length;
    }

    /// <summary>An area skill's contact: the player takes the hit when they still stand in the aimed area. The area is
    /// centred on the target cell captured when the action began; moving out of it dodges the hit.</summary>
    public static async Task MonsterAreaContact(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, int action, double radius, ushort sequence = 0)
    {
        if (sequence == 0) sequence = player.NextActionSequence();
        (int X, int Y) aim = default;
        double startedAt = 0, seconds = a.Seconds;
        if (!await SendMonsterAction(player, id, m, action, () =>
        {
            startedAt = AreaTime(player);
            var from = m.Walk.Position(startedAt);
            aim = player.Walk.Position(startedAt);
            seconds = MonsterBuffedSkillSeconds(m, a, a.Seconds);
            m.BusyUntil = startedAt + seconds;
            m.SwingGeneration = action;
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y, a.SkillId, sequence, player.MonsterOrderFlags, targetObjectId: player.Id);
        }, $"0x01ab monster 0x{id:x} ({m.Label}) uses area skill 0x{a.SkillId:x4}, radius {radius:0.#}")) return;
        if (!await WaitMonsterActionTime(player, id, m, action, startedAt + seconds * 0.5)) return;
        await MonsterAreaHit(player, id, m, a, action, aim, radius, sequence);
    }

    /// <summary>An area skill's hit at its contact: every golem and the player within <paramref name="radius"/> of
    /// <paramref name="aim"/>.</summary>
    public static Task MonsterAreaHit(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, int action, (int X, int Y) aim, double radius, ushort sequence,
        (int X, int Y)? pathFrom = null) =>
        MonsterAreaHit(player, id, m, a, action, aim, radius, sequence, reaveFrom: null, pathFrom: pathFrom);

    static async Task MonsterAreaHit(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, int action, (int X, int Y) aim, double radius, ushort sequence,
        (int X, int Y)? reaveFrom, (int X, int Y)? pathFrom = null, Func<(int X, int Y), bool>? coverage = null)
    {
        if (a.Damage.IsZero)
        {
            await MonsterAreaDebuffs(player, id, a, aim, radius);
            await LeaveSkillGround(player, id, a, aim);
            return;
        }
        var area = player.Area;
        Player[] peers = [];
        MonsterHitOutcome? outcome = null;
        bool contacted = false;
        bool hit = await SendMonsterAction(player, id, m, action, () =>
        {
            contacted = true;
            if (a.AreaHitsAllPlayers)
                peers = AreaPlayers(player).Where(peer => !ReferenceEquals(peer, player)).ToArray();
            return (outcome = AreaHitLocked(player, id, m, a, aim, radius, sequence, pathFrom, reaveFrom,
                includePeerAllies: !a.AreaHitsAllPlayers, coverage: coverage))?.HitPacket;
        }, $"0x01af monster 0x{id:x} area hit on the player");
        if (!contacted) return;
        if (peers.Length != 0)
            await Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, id, m, a, aim,
                radius, sequence, pathFrom, reaveFrom, coverage: coverage)));

        if (outcome is not null) await PresentMonsterHit(player, id, outcome);
        if (a.Effect == MinotaurSlamEffect && player.Layout.Id == MinotaurArea)
            await StartMinotaurRockfall(player, id, m, a, aim, radius);
        if (a.Aftershock is { } aftershock)
            await PlaceMonsterMarker(player, id, m,
                a with
                {
                    Damage = a.Damage.Scale(a.AftershockDamageFactor),
                    DamagingAilmentFactor = a.DamagingAilmentFactor * a.AftershockAilmentFactor,
                    AreaRadius = a.AftershockRadius > 0 ? a.AftershockRadius * m.Effects.AreaScaleFactor : radius,
                    Aftershock = null,
                },
                aftershock, aim);
        // Chilled ground lies where the skill landed, whether or not the player stood in it.
        if (hit || peers.Length != 0 || a.Ground is { Type: "Ice" } || a.Ground is not null && a.Effect is BossMoves.ForemanGroundSlamEffect or MercenaryVaalReapEffect or ArchitectBloodExplosion)
            await LeaveSkillGround(player, id, a, aim);
    }

    static Task MonsterPeerAreaHit(Player peer, GameArea area, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) aim, double radius, ushort sequence, (int X, int Y)? pathFrom = null,
        (int X, int Y)? reaveFrom = null, HashSet<uint>? hitOnce = null,
        Func<object, (int X, int Y), bool>? covers = null, Func<(int X, int Y), bool>? coverage = null, int contactLimit = int.MaxValue, Func<bool>? current = null, IReadOnlySet<uint>? targets = null,
        Func<uint, bool>? admitContact = null, double minionDamageFactor = 1,
        Action<uint, (int X, int Y)>? onTargetHit = null)
    {
        bool InSameArea() => !peer.Closed && !peer.LeavingArea && !peer.Immune && peer.PendingTransfer is null
            && ReferenceEquals(peer.Area, area) && !StagedAttack.HeldGeneral(monster) && (current?.Invoke() ?? true);
        if (!monster.CanFight(peer) || !InSameArea() || !peer.Connection.PlayerSent || peer.PlayerUpdatesState is not PlayerUpdatesState updates)
            return Task.CompletedTask;
        return AsPlayer(peer, updates, () => MonsterDetachedAreaHit(peer, id, monster, attack with { Ground = null },
            aim, radius, sequence, InSameArea, pathFrom, reaveFrom, hitOnce, covers, coverage, contactLimit, targets, admitContact,
            minionDamageFactor, onTargetHit));
    }

    /// <summary>The ground a monster skill leaves where it landed (MonsterAttack.Ground), unless its own action draws
    /// it on another object (a trap's: MonsterTraps).</summary>
    public static async Task LeaveSkillGround(Player player, uint owner, MonsterAttack a, (int X, int Y) at)
    {
        if (a.Ground is not { } ground || GroundKindOf(ground.Type, ground.ArtVariation) is not { } kind) return;
        var area = player.Area;
        await PlaceHostileGround(player, owner, ground.ClientDrawn ? kind with { Art = "" } : kind, ground.Stats, at,
            ground.Radius, ground.Seconds, lingerSeconds: ground.LingerSeconds, expectedArea: area);
        // The lightning vortex kind names shocked ground as its second buff (GroundEffectTypes BuffDefinition2).
        // Its skill names no magnitude, so it shocks for shocked ground's base 15%.
        if (ground.Type == "LightningVortex" && GroundKindOf("Lightning") is { } shock)
            await PlaceHostileGround(player, owner, shock with { Art = "" },
                new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPctFromShock] = 15 }, at, ground.Radius,
                ground.Seconds, expectedArea: area);
    }

    internal const int MercenaryMoltenWell = 6874;
    internal const int MercenaryScourstorm = 4343;
    const int MercenaryVaalGlacialHammerEffect = 1005;
    const ushort ChargedBlastAction = 0x20af, VaalGroundSlamAction = 0x2aa3, VaalGlacialHammerAction = 0xc665;

    static Task MonsterSlamOrHammerContact(Player player, uint id, SpawnedMonster m, MonsterAttack a, int action,
        ushort? type, (int X, int Y) aim, ushort sequence) => type switch
    {
        IceCrashUse.Action => RunMonsterIceCrash(player, id, m, a, a.Effect!.Value, aim, sequence),
        VaalGroundSlamAction => MonsterAreaHit(player, id, m, a, action, aim, a.AreaRadius * m.Effects.AreaScaleFactor, sequence),
        _ => MonsterContact(player, id, m, action, sequence, a, hammerAim: aim),
    };
    const string MonsterFlameblastTargetArt = "Metadata/Effects/Spells/monsters_effects/flameblast/flameblast_target.ao";
    const string MonsterFlameblastExplodeSmallArt = "Metadata/Effects/Spells/monsters_effects/flameblast/flameblast_explode_small.ao";
    const string MonsterFlameblastExplodeMediumArt = "Metadata/Effects/Spells/monsters_effects/flameblast/flameblast_explode_medium.ao";
    const string MonsterFlameblastExplodeLargeArt = "Metadata/Effects/Spells/monsters_effects/flameblast/flameblast_explode_large.ao";
    const string CelestialFlameblastTargetArt = "Metadata/Effects/Microtransactions/Spells/FlameBlast_celestial/celestial_flameblast_target.ao";
    const string CelestialFlameblastExplodeSmallArt = "Metadata/Effects/Microtransactions/Spells/FlameBlast_celestial/celestial_flameblast_explode_small.ao";
    const string CelestialFlameblastExplodeMediumArt = "Metadata/Effects/Microtransactions/Spells/FlameBlast_celestial/celestial_flameblast_explode_medium.ao";
    const string CelestialFlameblastExplodeLargeArt = "Metadata/Effects/Microtransactions/Spells/FlameBlast_celestial/celestial_flameblast_explode_large.ao";
    const double ChargedBlastImpactArtSeconds = 1.5;

    /// <summary>Monster ChargedBlast (Flameblast, ActionType 0x20af): spawns one server-owned ground telegraph ring
    /// (<c>flameblast_target.ao</c>) immediately as the cast starts with the native <c>ScaleOverTime</c> (0xe6d1) task
    /// smoothly expanding it from stage 1 to the final radius over the charge duration (preserving the loop animation,
    /// particles, and sound), cancelling cleanly if stunned, killed, or interrupted, then swaps the ring for the scaled
    /// explosion art and resolves the multi-player area hit.</summary>
    static async Task RunMonsterChargedBlast(Player player, uint id, SpawnedMonster m, MonsterAttack a, int effect,
        int action, (int X, int Y) centre, double startedAt, double seconds, ushort sequence)
    {
        var area = player.Area;
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, effect, m.Level).Stats;
        int repeats = Math.Max(0, stats.GetValueOrDefault(Stat.SkillRepeatCount));
        int stages = repeats > 0 ? Math.Clamp(1 + repeats, 1, 10)
            : Math.Clamp((int)Math.Round(seconds / 0.3), 1, 10);
        bool celestial = catalog.EffectId(effect)?.Contains("Celestial", StringComparison.Ordinal) ?? false;
        string markerArt = celestial ? CelestialFlameblastTargetArt : MonsterFlameblastTargetArt;
        string impactArt = celestial
            ? (stages < 5 ? CelestialFlameblastExplodeSmallArt : stages < 8 ? CelestialFlameblastExplodeMediumArt : CelestialFlameblastExplodeLargeArt)
            : (stages < 5 ? MonsterFlameblastExplodeSmallArt : stages < 8 ? MonsterFlameblastExplodeMediumArt : MonsterFlameblastExplodeLargeArt);
        double areaScale = m.Effects.AreaScaleFactor;
        double finalRadius = Math.Max(1, a.AreaRadius * areaScale);
        int baseRadius = stats.GetValueOrDefault(Stat.FlameblastBaseRadiusOverride) is > 0 and var ov ? ov : 2;
        double startRadius = repeats > 0
            ? Math.Max(1, Math.Min(finalRadius, SkillArea.Radius(baseRadius, stats.GetValueOrDefault, spell: true) * areaScale))
            : Math.Max(1, finalRadius * 0.25);
        uint markerId = await SpawnMonsterAreaEffect(player, area, id, m, centre, markerArt, startRadius, seconds + 0.5,
            endRadius: finalRadius, scaleSeconds: seconds);
        bool finished = false;
        try
        {
            if (!await WaitMonsterActionTime(player, id, m, action, startedAt + seconds))
                return;
            if (!MonsterActionCurrent(player, id, m, action))
                return;
            finished = true;
            await FinishMonsterAreaEffect(player, area, markerId, centre, impactArt, finalRadius, ChargedBlastImpactArtSeconds, endActionActorId: id);
            await MonsterAreaHit(player, id, m, a, action, centre, finalRadius, sequence);
        }
        finally
        {
            if (!finished && markerId != 0)
                await FinishMonsterAreaEffect(player, area, markerId, null, null, 0, 0);
        }
    }

    /// <summary>Monster Ice Crash (0x53d9): expands across three concentric stages spaced 0.4 s apart, matching the
    /// client's IceCrash_ animation rings, with each player/minion hit at most once across all three stages.</summary>
    static async Task RunMonsterIceCrash(Player player, uint id, SpawnedMonster m, MonsterAttack a, int effect,
        (int X, int Y) centre, ushort sequence)
    {
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), effect, m.Level).Stats;
        double scale = m.Effects.AreaScaleFactor;
        double Radius(int phase) => SkillArea.Radius(IceCrashUse.BaseRadius(phase, stats), stats.GetValueOrDefault, spell: false) * scale;
        double More(uint key, double fallback) => stats.GetValueOrDefault(key) is int pct and not 0 ? Math.Max(0, 1 + pct / 100d) : fallback;
        double stage1More = More(Stat.IceCrashFirstStageDamagePlusPctFinal, 1.0);
        double stage2More = More(Stat.IceCrashSecondHitDamagePlusPctFinal, 0.85);
        double stage3More = More(Stat.IceCrashThirdHitDamagePlusPctFinal, stage2More);
        (double Radius, double More)[] stages =
        [
            (Radius(0), stage1More),
            (Radius(1), stage2More),
            (Radius(2), stage3More),
        ];
        var struck = new HashSet<uint>();
        bool Still() => CurrentGameWork && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area)
            && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m);
        double started = AreaTime(player);
        for (int i = 0; i < stages.Length; i++)
        {
            if (i > 0)
            {
                double wait = started + i * 0.4 - AreaTime(player);
                if (wait > 0) await AreaDelay(player, wait);
                if (!Still()) return;
            }
            var (radius, more) = stages[i];
            if (radius <= 0) continue;
            var stageAttack = more == 1.0 ? a : a with { Damage = a.Damage.Scale(more) };
            await MonsterDetachedAreaHit(player, id, m, stageAttack, centre, radius, sequence, Still,
                pathFrom: null, reaveFrom: null, hitOnce: struck);
            if (Still())
                foreach (var peer in AreaPlayers(player).Where(peer => !ReferenceEquals(peer, player)).ToArray())
                    await MonsterPeerAreaHit(peer, area, id, m, stageAttack, centre, radius, sequence, hitOnce: struck);
        }
    }

    /// <summary>Monster Vaal Glacial Hammer (0xc665): raises a temporary ring of Frost Wall segments around the target
    /// cell for <c>base_skill_effect_duration</c> seconds.</summary>
    static void SpawnVaalGlacialHammerRing(Player player, uint id, SpawnedMonster m, int effect, (int X, int Y) aim)
    {
        var session = ProjectilesFor(player);
        var stats = GolemData.Skill(SkillsFor(player), effect, m.Level).Stats;
        int durationMs = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        double seconds = durationMs > 0 ? durationMs / 1000.0 : 4.0;
        double radius = SkillArea.Radius(11, stats.GetValueOrDefault, spell: false) * m.Effects.AreaScaleFactor;
        var area = player.Area;
        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area);
        session.ScheduleContact(GameServer.Core.Projectiles.ProjectileRuntime.Time(AreaTime(player)), Current,
            () => session.ReleaseFrostWallRing(id, aim, Math.Max(12, radius), seconds, team: 1, Current));
    }

    /// <summary>A monster skill's area hit that no longer belongs to the monster's own action: a trap of its going off,
    /// a strike that lands after the cast. It is gated on <paramref name="still"/> (its source still there) at the send
    /// gate instead of on the monster's current swing; the monster's stats and damage pipeline still make the hit.</summary>
    public static Task MonsterDetachedAreaHit(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, (int X, int Y) aim, double radius, ushort sequence, Func<bool> still,
        (int X, int Y)? pathFrom = null, (int X, int Y)? reaveFrom = null) =>
        MonsterDetachedAreaHit(player, id, m, a, aim, radius, sequence, still, pathFrom, reaveFrom, hitOnce: null);

    internal static async Task<bool> MonsterDetachedAreaHit(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, (int X, int Y) aim, double radius, ushort sequence, Func<bool> still,
        (int X, int Y)? pathFrom, (int X, int Y)? reaveFrom, HashSet<uint>? hitOnce,
        Func<object, (int X, int Y), bool>? covers = null, Func<(int X, int Y), bool>? coverage = null, int contactLimit = int.MaxValue, IReadOnlySet<uint>? targets = null,
        Func<uint, bool>? admitContact = null, double minionDamageFactor = 1,
        Action<uint, (int X, int Y)>? onTargetHit = null)
    {
        if (a.Damage.IsZero)
        {
            if (!still()) return false;
            await MonsterAreaDebuffs(player, id, a, aim, radius);
            if (still()) await LeaveSkillGround(player, id, a, aim);
            return false;
        }
        MonsterHitOutcome? outcome = null;
        await SendWorldRecord(player, id, [], $"0x01af monster 0x{id:x} ({m.Label}) area hit on the player",
            atGate: () =>
            {
                using (ProjectileMutation(player, phase: "send"))
                {
                    if (!still() || player.Paused || player.PlayerLife == 0) return null;
                    var bytes = (outcome = AreaHitLocked(player, id, m, a, aim, radius, sequence, pathFrom, reaveFrom, hitOnce, covers: covers, coverage: coverage, contactLimit: contactLimit, targets: targets, admitContact: admitContact, minionDamageFactor: minionDamageFactor, onTargetHit: onTargetHit))?.HitPacket;
                    return bytes;
                }
            });
        if (outcome is not null) await PresentMonsterHit(player, id, outcome);
        if (still()) await LeaveSkillGround(player, id, a, aim);
        return outcome is not null;
    }

    public const ushort BoneRoilBuffRow = 598; // BuffDefinitions talisman_degen
    const int BoneRoilMaxStacks = 20; // max_talisman_degen_stacks

    static Task ApplyMonsterDebuff(Player player, uint caster, MonsterDebuffSpec spec) =>
        spec.Row != 0 && BuffRows.Of(spec.Row) is null ? Task.CompletedTask
        : spec.Row == BoneRoilBuffRow
            ? AddCountedPlayerDebuff(player, spec.Row, caster, spec.Stats, spec.Seconds, BoneRoilMaxStacks)
            : AddPlayerDebuff(player, spec.Row, caster, spec.Stats, spec.Seconds);

    /// <summary>A skill that deals no damage (Wither): the player standing in its area at its contact gets its debuffs,
    /// with no hit.</summary>
    static async Task MonsterAreaDebuffs(Player player, uint id, MonsterAttack a, (int X, int Y) aim, double radius)
    {
        if (a.Debuffs.Count == 0) return;
        bool inside;
        inside = !InGracePeriod(player) && player.PlayerLife > 0 && Dist(player.Walk.Position(AreaTime(player)), aim) <= radius;
        if (!inside) return;
        var instance = player.Instance;
        foreach (var spec in a.Debuffs)
            if (ReferenceEquals(player.Instance, instance)) await ApplyMonsterDebuff(player, id, spec);
    }

    // At the send gate: every golem and the player within radius of aim take the hit; the player's outcome, or null.
    static MonsterHitOutcome? AreaHitLocked(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        (int X, int Y) aim, double radius, ushort sequence, (int X, int Y)? pathFrom = null,
        (int X, int Y)? reaveFrom = null, HashSet<uint>? hitOnce = null, bool includePeerAllies = false,
        Func<object, (int X, int Y), bool>? covers = null, Func<(int X, int Y), bool>? coverage = null, int contactLimit = int.MaxValue, IReadOnlySet<uint>? targets = null,
        Func<uint, bool>? admitContact = null, double minionDamageFactor = 1,
        Action<uint, (int X, int Y)>? onTargetHit = null)
    {
        if (InGracePeriod(player)) return null;
        double now = AreaTime(player);
        var here = player.Walk.Position(now);
        MonsterAttack HitAt((int X, int Y) position, uint target, bool minion = false)
        {
            int more = a.DamageMoreAtAreaCentre != 0 && Dist(position, aim) <= radius / 3 ? a.DamageMoreAtAreaCentre : 0;
            double factor = DamageFactor(more) * DamageFactor(a.FirstBlow?.MoreAgainst(target) ?? 0)
                * (minion && minionDamageFactor != 1 ? minionDamageFactor : 1);
            return factor == 1 ? a : a with { Damage = a.Damage.Scale(factor) };
        }
        ReaveArc? reave = null;
        int reaveStages = 0, reaveCap = 0;
        if (reaveFrom is { } from)
        {
            double moreArea = 1;
            if (a.Effect == BoarBanditReaveEffect)
            {
                var stats = GolemData.Skill(SkillsFor(player), BoarBanditReaveEffect, m.Level).Stats;
                reaveStages = MonsterReaveStages(m, now);
                reaveCap = ReaveCap(key => stats.GetValueOrDefault(key));
                moreArea += stats.GetValueOrDefault(Stat.ReaveAreaOfEffectPlusPctFinalPerStage) * reaveStages / 100d;
            }
            reave = ReaveArea(from, aim, (int)Math.Floor(radius * Math.Sqrt(Math.Max(0, moreArea))), 0, 0);
        }
        var start = pathFrom ?? aim;
        double dx = aim.X - start.X, dy = aim.Y - start.Y, lengthSquared = dx * dx + dy * dy;
        // GeometryAttack shape 3 uses the same rounded tip and square body overlap as
        // Eviscerate (1419ca290, 1419cc850, 1419ccbe0). Both dimensions scale before truncation.
        EviscerateWave? tunnel = null;
        if (pathFrom is not null && a.Effect is 7451 or 7452 && MonsterCandidateCues.IsLycia(m.Variety))
        {
            if (lengthSquared == 0) return null;
            double scale = Math.Floor(100 * m.Effects.AreaScaleFactor) / 100;
            radius = Math.Truncate((a.Effect == 7451 ? 10 : 20) * scale) / 2;
            tunnel = EviscerateWave.At(new ProjectileVector(dx, dy).Unit, Math.Truncate(110 * scale));
            (dx, dy) = tunnel.Value.Tip;
            lengthSquared = dx * dx + dy * dy;
        }
        // GeometryAttack 740, 748/749, 752/753 and 759/760 are sectors (shape 2).
        double? arc = pathFrom is not null && a.Effect is int sector
            && (MonsterCombos.DaggerSweep(sector) || MonsterCombos.GuardConeArrow(sector))
            ? Math.Sqrt(lengthSquared) * Math.Cos(MonsterCombos.GuardSector(SkillsFor(player), sector).Int("__col23") * Math.PI / 360)
            : null;
        double radiusSquared = radius * radius;
        (double X, double Y) Closest((int X, int Y) at)
        {
            if (arc.HasValue) return start;
            if (lengthSquared == 0) return aim;
            double fraction = Math.Clamp(((at.X - start.X) * dx + (at.Y - start.Y) * dy) / lengthSquared, 0, 1);
            return (start.X + fraction * dx, start.Y + fraction * dy);
        }
        bool Inside((int X, int Y) at, (double X, double Y) centre, SpawnedMonster? target = null)
        {
            if (coverage is not null && !coverage(at)) return false;
            if (covers is not null) return covers((object?)target ?? player, at);
            if (tunnel is { } beam)
                return beam.Covers(new(at.X - start.X, at.Y - start.Y), radius,
                    target is null ? LivingCollision.PlayerSize : Math.Max(0, LivingCollision.Size(target)));
            double px = at.X - centre.X, py = at.Y - centre.Y;
            double squared = px * px + py * py;
            return squared <= radiusSquared && (arc is not double edge || squared == 0
                || lengthSquared > 0 && px * dx + py * dy >= Math.Sqrt(squared) * edge);
        }
        bool Touches(SpawnedMonster target)
        {
            var at = target.Walk.Position(now);
            return reave is { } arc ? arc.Covers(at, 0) : Inside(at, Closest(at), target);
        }
        bool TryContact(uint entity) => targets?.Contains(entity) != false
            && admitContact?.Invoke(entity) != false
            && (hitOnce is null || hitOnce.Count < contactLimit && hitOnce.Add(entity));
        bool RegisterHit(uint target, (int X, int Y) at, bool landed)
        {
            if (landed) onTargetHit?.Invoke(target, at);
            return landed;
        }

        // A party-wide attack resolves once per player, a single-target splash only on
        // the attacker's chosen connection. In either case test each NPC once.
        if (m.Hostile)
            foreach (var entry in ObservedAllies(player))
                if (entry.TryGetTarget(out var ally) && (includePeerAllies || ally.Owner == player)
                    && ally.Current(player) && !a.Damage.IsZero && !InGracePeriod(ally.Owner) && Touches(ally.Body)
                    && TryContact(ally.Id))
                    ally.Hit(id, now, a);
        bool allyHit = false;
        foreach (var golem in player.Golems.All.Values.Concat(player.Reservations.Fighters.Values)
            .Concat(player.Summons.Fighters.Values).ToArray())
            if (!golem.Monster.Dead && Touches(golem.Monster) && TryContact(golem.Id))
            {
                allyHit |= RegisterHit(golem.Id, golem.Monster.Walk.Position(now), GolemTakeHitLocked(player, golem, id, m, HitAt(golem.Monster.Walk.Position(now), golem.Id, minion: true), now,
                    area: true, reflectedPhysical: false, sequence: sequence));
            }
        if (DarkEffigies.TryGetValue(player, out var effigy) && Touches(effigy.Body) && TryContact(effigy.Id))
        {
            allyHit |= RegisterHit(effigy.Id, effigy.Body.Walk.Position(now), DarkEffigyEnemyHitLocked(effigy, id, m, HitAt(effigy.Body.Walk.Position(now), effigy.Id, minion: true), now, sequence));
        }
        if (player.Companion is { } comp && CompanionAliveInArea(player, comp) && Touches(comp.Monster) && TryContact(comp.EntityId))
        {
            allyHit |= RegisterHit(comp.EntityId, comp.Monster.Walk.Position(now), CompanionTakeEnemyHitLocked(player, comp, id, m, HitAt(comp.Monster.Walk.Position(now), comp.EntityId, minion: true), now,
                area: true, sequence: sequence));
        }
        bool totemHit = false;
        if (targets is not null)
            foreach (var totem in player.Totems.All.ToArray())
                if (Inside(totem.At, Closest(totem.At)) && TryContact(totem.Id))
                    totemHit |= TotemTakeHitLocked(player, totem, id, m, HitAt(totem.At, totem.Id), now, 1, sequence);
        var centre = Closest(here);
        MonsterHitOutcome? outcome = null;
        if (player.PlayerLife > 0 && (reave is { } sweep ? sweep.Covers(here, LivingCollision.PlayerSize) : Inside(here, centre))
            && TryContact(player.Id))
            outcome = CommitMonsterHitLocked(player, id, m, HitAt(here, player.Id), now, here,
                reaveFrom ?? ((int)Math.Round(centre.X), (int)Math.Round(centre.Y)), checkRange: false, sequence: sequence, areaHit: true);
        RegisterHit(player.Id, here, outcome is { Blocked: false });
        bool hit = allyHit || outcome is { Blocked: false };
        if (reaveCap > 0 && hit) GainMonsterReaveStage(m, now, reaveStages, reaveCap);
        if (hit || totemHit) a.AreaHitConfirmed?.Invoke();
        return outcome;
    }

    const int PietyArcEffect = 2315; // GrantedEffects.PietyArc

    // A melee contact at the clip's keyframe: committed at the actual send gate under the monster's action, so a
    // flinch accepted while it was queued suppresses both the packet and the life mutation. A ranged monster's shot commits
    // the same pipeline when its flight reaches the player instead (Program.ProjectileHostile.cs).
    static async Task RunMercenaryDoubleStrike(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double seconds)
    {
        var clip = StanceClipOf(player, monster, attack, sequence);
        if (clip is null && monster.Variety is { } variety)
            clip = SkillsFor(player).MonsterContact(variety.Id, "DoubleStrike", sequence);
        double previous = 0;
        for (int hit = 0; hit < attack.Hits; hit++)
        {
            // shortcut: equally space strike contacts when the weapon rig has no matching event.
            double fraction = clip?.ContactFractionAt(hit)
                ?? (hit == 0 ? clip?.ContactFraction : null)
                ?? previous + (1 - previous) / (attack.Hits - hit + 1);
            previous = fraction;
            if (!await WaitMonsterActionTime(player, id, monster, action, startedAt + seconds * fraction)) return;
            await MonsterContact(player, id, monster, action, sequence, attack);
        }
    }

    // The Abyss Vendigo's combo (GrantedEffects 6416, the DualStrike clip's three contacts at 566 / 966 / 1733 ms of a
    // 2300 ms swing): one contact per clip keyframe under the monster's own action, the third 30% harder by the use's
    // maligaro_combo_attack_third_hit_damage_+%_final stat at the monster's level. Built like RunMercenaryDoubleStrike.
    static async Task RunAbyssVendigoCombo(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double seconds)
    {
        var clip = StanceClipOf(player, monster, attack, sequence);
        if (clip is null && monster.Variety is { } variety)
            clip = SkillsFor(player).MonsterContact(variety.Id, "DualStrike", sequence);
        var stats = GolemData.Skill(SkillsFor(player), AbyssVendigoComboAttack, monster.Level).Stats;
        double thirdMore = stats.GetValueOrDefault(Stat.MaligaroComboAttackThirdHitDamagePlusPctFinal)
            is int pct and not 0 ? Math.Max(0, 1 + pct / 100d) : 1.0;
        double previous = 0;
        for (int hit = 0; hit < 3; hit++)
        {
            // The clip's own contact frames (monster_contacts path: clip.Contacts, e.g. 566 / 966 / 1733 of 2300 ms,
            // the SyndicateContacts precedent clip.Contacts[i].Ms / clip.LengthMs); evenly spaced only when the clip
            // names fewer contacts than three.
            double fraction = clip?.ContactFractionAt(hit)
                ?? (clip is { LengthMs: > 0 } cl && cl.Contacts?.Count > hit
                    ? (double?)Math.Clamp((double)cl.Contacts[hit].Ms / cl.LengthMs, 0, 1) : null)
                ?? (hit == 0 ? clip?.ContactFraction : null)
                ?? previous + (1 - previous) / (3 - hit);
            previous = fraction;
            if (!await WaitMonsterActionTime(player, id, monster, action, startedAt + seconds * fraction)) return;
            var use = thirdMore != 1.0 && hit == 2 ? attack with { Damage = attack.Damage.Scale(thirdMore) } : attack;
            await MonsterContact(player, id, monster, action, sequence, use);
        }
    }

    public static Task MonsterContact(Player player,
        uint id, SpawnedMonster m, int action, ushort sequence = MonsterActionSequence, MonsterAttack? use = null) =>
        MonsterContact(player, id, m, action, sequence, use, hammerAim: null);

    internal static async Task MonsterContact(Player player, uint id, SpawnedMonster m, int action, ushort sequence,
        MonsterAttack? use, (int X, int Y)? hammerAim, uint? arcMinion = null, (int X, int Y)? strikeAim = null,
        SpawnedMonster.AreaBinding? binding = null)
    {
        if ((use ?? m.Attack) is not { } a) return;
        if (a.Effect == MercenarySmite)
        {
            await MercenarySmiteContact(player, id, m, a, action, sequence);
            return;
        }
        MonsterHitOutcome? outcome = null;
        (int X, int Y) contact = default;
        MeleeSplashStrike? splash = null;
        int release = 0;
        (int X, int Y)? doubleAt = null;
        bool sent = false;
        try
        {
            sent = await SendMonsterAction(player, id, m, action, () =>
            {
                // A monster removed and reattached under the same id no longer owns the original contact.
                if (binding is not null && !ReferenceEquals(binding, m.Binding)) return null;
                if (InGracePeriod(player)) return null;
                // The contact time is the later of the projectile runtime's committed time (a buffered input cannot
                // rewrite that history) and the connection clock: the runtime is not advanced at this gate, so its
                // time can lag a clock read the life tick or a mortar landing already made, and the fortification
                // and recent-hit trackers refuse to go backwards (review 2026-10-30: the refusal faulted the
                // swing's task and the hit was lost).
                double now = Math.Max(ProjectileWorldTime(player), AreaTime(player));
                // A freeze that landed during the swing interrupts it.
                if (MonsterActionFactor(m, now) == 0)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({m.Label}) "
                        + $"frozen: its swing is cancelled");
                    return null;
                }
                // Yorishi's area-owned wall is armed on a landed hit (including a minion), never at the cast
                // aim as well.
                if (hammerAim is { } centre && a.Effect is int hammer
                    && hammer != MercenaryVaalGlacialHammerEffect && !IsYorishiIcePrison(m, a))
                    SpawnVaalGlacialHammerRing(player, id, m, hammer, centre);
                contact = player.Walk.Position(now);
                if (a.Effect == PietyArcEffect) release = unchecked(action - m.RecipientDeathInvalidations);
                var here = contact;
                var from = m.Walk.Position(now);
                if (arcMinion is uint relay)
                {
                    if (!player.Area.Monsters.TryGetValue(relay, out var minion)
                        || !IsArcMinion(minion, id, a.ArcMinionVarietyHash)) return null;
                    from = minion.Walk.Position(now);
                    if (Dist(here, from) > a.ArcMinionChainRange) return null;
                }
                outcome = arcMinion is null
                    ? CommitMonsterMeleeContact(player, id, m, a, now, contact, strikeAim, sequence, out splash)
                    : CommitMonsterHitLocked(player, id, m, a, now, here, from,
                        checkRange: false, sequence: sequence);
                if (hammerAim is not null && a.Effect == MercenaryVaalGlacialHammerEffect && outcome is not null)
                    SpawnVaalGlacialHammerRing(player, id, m, MercenaryVaalGlacialHammerEffect, contact);
                if (outcome is { Blocked: false } && a.Effect == MercenaryDoubleStrike && a.Summon is not null
                    && !MonsterDamageSuppressed(m, now))
                    doubleAt = m.Walk.Position(now);
                return outcome?.HitPacket;
            }, ServerTrace.Combat
                ? $"0x01af monster 0x{id:x} hit on the player (kind 3, sequence 0x{sequence:x4})" : null);
            if (sent && outcome is not null) await PresentMonsterHit(player, id, outcome);
            if (outcome is { Blocked: false, StunSeconds: > 0 } && a.Effect == MercenaryBoneshatter
                && !MonsterDamageSuppressed(m, AreaTime(player)))
                ReleaseMercenaryBoneshatterPulse(player, id, m, a, outcome.StunSeconds, contact, player.Id);
            if (sent && doubleAt is { } at && a.Summon is { } doubles)
                await MonsterSummon(player, id, m, doubles, at);
            if (!sent || outcome is null) return;
            MapEssences.MiseryOnAttack(player, m, player);
        }
        finally
        {
            // The splash follows the committed hit, not the send: a socket write that throws after the commit
            // must still splash the other players and minions.
            if (outcome is not null) await MonsterMeleeSplash(player, splash);
        }
        if (a.Effect == PietyArcEffect) await ChainPietyArc(player, id, m, release, sequence, a, contact);
    }

    static async Task ChainPietyArc(Player first, uint id, SpawnedMonster monster, int release, ushort sequence,
        MonsterAttack attack, (int X, int Y) from)
    {
        if (first.Instance is not { } instance) return;
        var catalog = SkillsFor(first);
        var skill = NativeMonsterSkillStats(catalog, PietyArcEffect, monster.Level);
        int chains = NativeMonsterStat(skill, Stat.NumberOfChains);
        int range = NativeMonsterStat(skill, Stat.ArcChainDistance);
        if (range <= 0)
            range = NativeMonsterStat(NativeMonsterSkillStats(catalog, catalog.EffectRow("Arc"), monster.Level), Stat.ArcChainDistance);
        if (chains <= 0 || range <= 0) return;

        var visited = new HashSet<uint> { first.Id };
        // Damage settlement and the death notification can both retire the recipient's queued hits.
        // Only those bumps are transparent to this release. Flinch, stage and newer orders still cancel it.
        int ActionForRelease() => unchecked(release + monster.RecipientDeathInvalidations);
        bool Eligible(Player peer) => !peer.Paused && ReferenceEquals(peer.Instance, instance)
            && !InGracePeriod(peer) && MonsterActionCurrent(peer, id, monster, ActionForRelease());
        bool InReach(Player peer, (int X, int Y) at) => Dist(from, at) <= range
            && (peer.Layout.Sight is not { } sight || !GameServer.Core.World.ClientPathfinder.LineBelow(from, at, sight, 1));

        while (chains > 0)
        {
            var next = instance.Presence.PlayersExcept(first.Id)
                .Where(peer => !visited.Contains(peer.Id) && Eligible(peer))
                .Select(peer => (Peer: peer, Position: peer.Walk.Position(AreaTime(peer))))
                .Where(candidate => InReach(candidate.Peer, candidate.Position))
                .OrderBy(candidate => Dist(from, candidate.Position)).ThenBy(candidate => candidate.Peer.Id)
                .Select(candidate => candidate.Peer).FirstOrDefault();
            if (next is null) break;
            visited.Add(next.Id);
            MonsterHitOutcome? chained = null;
            bool selected = false;
            await SendMonsterAction(next, id, monster, ActionForRelease(), () =>
            {
                if (!Eligible(next)) return null;
                double now = Math.Max(ProjectileWorldTime(next), AreaTime(next));
                var at = next.Walk.Position(now);
                if (!InReach(next, at) || MonsterActionFactor(monster, now) == 0) return null;
                selected = true;
                chained = CommitMonsterHitLocked(next, id, monster, attack, now, at, from, checkRange: false, sequence: sequence);
                from = at;
                return chained?.HitPacket;
            }, ServerTrace.Combat ? $"0x01af monster 0x{id:x} Piety Arc chain (sequence 0x{sequence:x4})" : null);
            if (!selected) continue;
            chains--;
            if (chained is null) continue;
            await PresentMonsterHit(next, id, chained);
            MapEssences.MiseryOnAttack(next, monster, next);
        }
    }

    static int DamageTakenFromMonster(SpawnedMonster? monster, IReadOnlyDictionary<uint, int> stats)
    {
        if (monster?.Variety is not { } variety) return 0;
        int skeletons = stats.GetValueOrDefault(Stat.DamageTakenPlusPctFromSkeletons);
        int ghosts = stats.GetValueOrDefault(Stat.DamageTakenPlusPctFromGhosts);
        return (skeletons != 0 && MonsterModRolls.HasVarietyTag(variety.Row, "skeleton") ? skeletons : 0)
            + (ghosts != 0 && MonsterModRolls.HasVarietyTag(variety.Row, "ghost") ? ghosts : 0);
    }

    /// <summary>The monster hit packet's flags: generic particles (0x4000), main hand (0x0200) and blood (0x0001) always,
    /// 0x0040 for a blocked hit and 0x0020 for a critical strike (action-hit-packet-3.29.3b.md §2).</summary>
    public static ushort MonsterHitFlags(bool blocked, bool critical) =>
        (ushort)(0x4201 | (blocked ? 0x0040 : 0) | (critical ? 0x0020 : 0));

    static DamagePacket RollModifiedMonsterHit(DamagePacket hit, Random random, HitRollModifiers rolls,
        int lightningExtraRolls, bool unlucky)
    {
        int normal = rolls.EnemyDamageExtraRolls;
        int physical = ActorScale.Saturate((long)normal + rolls.EnemyPhysicalExtraRolls);
        int lightning = ActorScale.Saturate((long)normal + lightningExtraRolls);
        if (unlucky)
        {
            normal = UnluckyDamageRolls(normal);
            physical = UnluckyDamageRolls(physical);
            lightning = UnluckyDamageRolls(lightning);
        }
        return hit.Roll(random, normal, physical, lightning);
    }

    /// <summary>What a monster's hit on the player did (CommitMonsterHitLocked), for the packets that present it.</summary>
    public sealed record MonsterHitOutcome(byte[] HitPacket, uint Life, uint Mana, uint ManaBefore, int Damage, int RawDamage,
        bool Blocked, bool Critical, PlayerRecoveryIntent? Recovery, RecentEnemyHits.Decision Armour, bool Spirit = false)
    {
        /// <summary>The caster and the debuffs its unblocked hit puts on the player (MonsterAttack.Debuffs).</summary>
        public (uint Caster, IReadOnlyList<MonsterDebuffSpec> Specs)? Debuffs { get; init; }
        internal MercenarySurgeGround? SurgeGround { get; init; }
        /// <summary>The spells this attack hit casts (monster_cast_spell_%_on_attack_hit) and the cell it struck.</summary>
        internal MonsterSiphon? Siphon { get; init; }
        internal (SpawnedMonster Caster, IReadOnlyList<int> Effects, (int X, int Y) At)? AttackHitSpells { get; init; }
        public double StunSeconds { get; init; }
    }

    static bool TauntedForHit(Player player, SpawnedMonster target, double now) =>
        target.TauntedUntil > now || target.DecoyTaunt is { } decoy && decoy.Until > now
        || ActiveMinionTaunter(player, target.ObjectId, target, now) is not null
        || ActiveCompanionTaunter(player, target, now) is not null;

    static int NearbyBastionBlock(Player owner, (int X, int Y) at, double now, bool spell, bool includeOwner)
    {
        uint stat = spell ? Stat.YouAndAlliesAdditionalSpellBlockPctIfCastSpellRecently : Stat.YouAndAlliesAdditionalBlockPctIfHaveAttackedRecently;
        string condition = spell ? StatConditions.CastSpell : StatConditions.UsedAttack;
        int block = 0;
        foreach (var ally in AreaPlayers(owner))
            if ((includeOwner || !ReferenceEquals(ally, owner)) && ally.PlayerLife > 0
                && ally.RecentEvents.Happened(condition, now) && Dist(at, ally.Walk.Position(now)) <= 60)
                block = Math.Max(block, ally.StatSourcesCache?.Sources.GetValueOrDefault(stat) ?? 0);
        return block;
    }

    // The player's chance to block a monster's hit (0 when blocking is disabled). Shared by monster hits and map Thorns.
    internal static int PlayerBlockChanceAgainst(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int> stats,
        MapMods? map, double now, bool spell, bool projectile, bool attackHit)
    {
        int StatOf(uint key) => stats.GetValueOrDefault(key);
        int blockChance = spell ? player.Pools.SpellBlockChance : player.Pools.BlockChance;
        if (projectile)
            blockChance = stats.GetValueOrDefault(spell ? Stat.SpellProjectileBlockPct : Stat.ProjectileAttackBlockPct, blockChance);
        int nearby = NearbyBastionBlock(player, player.Walk.Position(now), now, spell, includeOwner: false);
        string condition = spell ? StatConditions.CastSpell : StatConditions.UsedAttack;
        int own = player.RecentEvents.Happened(condition, now)
            ? StatOf(spell ? Stat.YouAndAlliesAdditionalSpellBlockPctIfCastSpellRecently : Stat.YouAndAlliesAdditionalBlockPctIfHaveAttackedRecently) : 0;
        if (nearby > own)
            blockChance = (int)Math.Clamp((long)blockChance + nearby - own, 0,
                Math.Max(0, spell ? player.Pools.SpellBlockChanceMax : player.Pools.BlockChanceMax));
        if (attackHit && !spell) blockChance = RecentFireBlock(player, stats, blockChance, now);
        if (attackHit && !spell)
        {
            long bonus = 0;
            if (StatOf(Stat.BlockChancePctVsCursedEnemies) is not 0 and var cursedBlock && m.Curses.HasActive(now))
                bonus += cursedBlock;
            if (StatOf(Stat.BlockChancePctVsTauntedEnemies) is not 0 and var tauntedBlock && TauntedForHit(player, m, now))
                bonus += tauntedBlock;
            if (bonus != 0)
                blockChance = (int)Math.Clamp(blockChance + bonus, 0, Math.Max(0, player.Pools.BlockChanceMax));
        }
        if (StatOf(Stat.NeverBlock) != 0 || StatOf(spell ? Stat.CannotBlockSpells : Stat.CannotBlockAttacks) != 0
            || map is not null && (map.Get(Stat.MapPlayerCannotBlock) != 0
            || map.Get(spell ? Stat.MapPlayerCannotBlockSpells : Stat.MapPlayerCannotBlockAttacks) != 0))
            return 0;
        return blockChance;
    }

    static bool RollPlayerBlock(Player player, int chance, IReadOnlyDictionary<uint, int> stats, double now, bool spell)
    {
        long luck = PlayerHitMitigation.BlockLuck(stats.GetValueOrDefault, spell,
            player.RecentEvents.Happened(StatConditions.Blocked, now));
        bool forceLucky = spell ? player.ForceSpellBlockLucky : player.ForceAttackBlockLucky;
        bool stable = stats.GetValueOrDefault(Stat.LuckyOrUnluckyEffectsAreInsteadUnexciting) != 0;
        return DamageModel.Blocks(chance, player.IncomingHitRandom.NextDouble() * 100, luck > 0 || forceLucky, luck < 0, stable);
    }

    static bool TargetCannotEvade(IReadOnlyDictionary<uint, int> target) =>
        target.GetValueOrDefault(Stat.KeystoneUnwaveringStance) != 0 || target.GetValueOrDefault(Stat.CannotEvade) != 0
        || target.GetValueOrDefault(Stat.BaseCannotEvade) != 0 || target.GetValueOrDefault(Stat.MapCannotEvade) != 0
        || target.GetValueOrDefault(Stat.AttacksAlwaysHitYou) != 0;

    static bool MonsterAttackCannotBeEvaded(MonsterModEffects source, IReadOnlyDictionary<uint, int> target) =>
        TargetCannotEvade(target) || AttackAccuracyProfile.AlwaysHits(source.Stats) || source[Stat.MapMonstersAlwaysHit] != 0;

    // The chance a monster's hit lands on the player before the evasion entropy roll: its accuracy against the player's
    // evasion rating, the cannot-evade list and the attack-only evade terms. Shared by monster hits and map Thorns.
    internal static int AttackHitChanceAgainstPlayer(Player player, uint id, SpawnedMonster m,
        IReadOnlyDictionary<uint, int> stats, double now, bool projectile, bool melee, bool attackHit,
        out bool cannotEvade, out int monsterAccuracy, out int evasion)
    {
        int baseAccuracy = m.Effects.Accuracy(Monsters.BaseAccuracy(m.Variety, m.Level) ?? 0);
        monsterAccuracy = MonsterBlindRating(player, id, m, baseAccuracy, now, stats);
        evasion = TimedBlind.Apply(PlayerEvasionBase(player, now), PlayerBlindPenalty(player, stats));
        evasion = EvasionKeystones.Rating(evasion, projectile, melee, stats);
        int hitChance = DamageModel.AccuracyHitChance(evasion, monsterAccuracy);
        cannotEvade = MonsterAttackCannotBeEvaded(m.Effects, stats);
        if (attackHit && !cannotEvade && stats.GetValueOrDefault(Stat.ChanceToEvadeAttacksPct) is int additionalEvade and not 0)
            hitChance = (int)Math.Clamp((long)hitChance - additionalEvade, 5L, 100L);
        if (attackHit && !cannotEvade && melee && !projectile
            && stats.GetValueOrDefault(Stat.MasteryChanceToEvadeMeleeAttacksPlusPctFinal) is int evadeMore and not 0)
        {
            long evade = (100L - hitChance) * Math.Max(0, 100L + evadeMore) / 100;
            hitChance = (int)Math.Clamp(100 - evade, 5, 100);
        }
        if (attackHit && !cannotEvade && stats.GetValueOrDefault(Stat.ChanceToEvadeAttacksPlusPctFinal) is int attackEvadeMore and not 0)
        {
            long evade = (100L - hitChance) * Math.Max(0, 100L + attackEvadeMore) / 100;
            hitChance = (int)Math.Clamp(100 - evade, 5, 100);
        }
        if (attackHit && !cannotEvade && stats.GetValueOrDefault(Stat.KeystoneWindDancer) != 0 && player.RecentEvents.Happened(EnemyAttackHit, now))
            hitChance = Math.Max(5, 100 - (100 - hitChance) * 110 / 100);
        return hitChance;
    }

    // The monster's hit on the player, committed in the area's frame at the moment it lands: reach (melee only),
    // evasion, the mod-rolled packet, block, armour, resistances, ailments, recovery and death. Null when it misses or is
    // evaded. `from` is where the hit comes from: the monster for a swing, the shot's contact point for a projectile.
    public static MonsterHitOutcome? CommitMonsterHitLocked(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        double now, (int X, int Y) here, (int X, int Y) from, bool checkRange, ushort sequence = MonsterActionSequence) =>
        CommitMonsterHitLocked(player, id, m, a, now, here, from, checkRange, sequence, areaHit: false);

    // A caller that tested a circle, cone or beam already knows this even when the skill has no radius.
    public static MonsterHitOutcome? CommitMonsterHitLocked(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        double now, (int X, int Y) here, (int X, int Y) from, bool checkRange, ushort sequence, bool areaHit) =>
        CommitMonsterHitLocked(player, id, m, a, now, here, from, checkRange, sequence, areaHit, out _);

    // hitRolled: the hit was decided, by the player's avoidance, by attacks_never_hit_you (no roll) or by the hit's own
    // rolls; false for a hit refused before that (a retired producer, a friendly cast's shield, a chain hook, out of
    // range, immunity to what is this far away).
    static MonsterHitOutcome? CommitMonsterHitLocked(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        double now, (int X, int Y) here, (int X, int Y) from, bool checkRange, ushort sequence, bool areaHit, out bool hitRolled)
    {
        hitRolled = false;
        // A retired producer is refused before recording an accepted hit or touching any current resource state.
        if (!CurrentGameWork || !m.CanFight(player)) return null;
        if (FriendlyCastShieldBlocksLocked(player, m, here, now)) return null;
        if (MercenaryChainHookContact(player, id, m, a, here, now, sequence)) return null;
        bool spellHit = a.Spell && !a.Secondary, attackHit = !a.Spell && !a.Secondary;
        bool projectile = a.ProjectileContact;
        bool isProjectileArea = !a.ProjectileContact && a.Projectile is not null
            && (areaHit || a.AreaRadius > 0 || a.Projectile.AreaRadius > 0 || a.Projectile.Lobbed);
        bool meleeHit = attackHit && !a.Ranged && !projectile && !isProjectileArea;
        int priorContacts = player.RecentEnemyHits.Count(now);
        using var defenceTime = FortificationOf(player).Capture(now);
        // Resolve lazy final defences here, never at AI collection or before a queued echo/pause wait.
        var stats = PlayerStatValues(player);
        int StatOf(uint key) => stats.GetValueOrDefault(key);
        var reduction = PlayerDamageReduction(player, stats);
        if (checkRange && Dist(here, from) > a.Range + 2)
        {
            if (ServerTrace.Combat)
                Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} missed: the player is {Dist(here, from):0.0} away");
            return null;
        }
        if (spellHit && !a.CannotBeBlockedDodgedOrSuppressed && DodgesSpellHit(player))
        {
            hitRolled = true;
            GameEvents.RunPlayerHitAvoided(player, id, m, "dodged", DamagePacket.Empty, now);
            return null;
        }
        if (attackHit && StatOf(Stat.AttacksNeverHitYou) != 0)
        {
            hitRolled = true;
            GameEvents.RunPlayerHitAvoided(player, id, m, "evaded", DamagePacket.Empty, now);
            return null;
        }
        if (StatOf(Stat.CannotBeDamagedByThingsOutsideRadius) is > 0 and var shieldRadius
            && Dist(here, m.Walk.Position(now)) > shieldRadius)
            return null;
        hitRolled = true;
        // The monster's accuracy comes from DefaultMonsterStats at its level. Evasion uses PoE's shared entropy
        // counter: every attack adds its hit chance, and reaching 100 consumes 100 and hits (evasion cannot streak
        // indefinitely). A new counter starts after 3.33 s without an attack.
        int hitChance = AttackHitChanceAgainstPlayer(player, id, m, stats, now, projectile, meleeHit,
            attackHit, out bool cannotEvade, out int monsterAccuracy, out int evasion);
        if (attackHit && !a.GuaranteedAccuracy && !a.CannotBeEvaded && a.Effect != MercenaryVaalGroundSlamEffect && !cannotEvade && a.Effect != MercenaryVaalMoltenStrikeEffect && EvadesLocked(player, hitChance, now))
        {
            if (ServerTrace.Combat)
                Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({m.Label}) evaded: accuracy {monsterAccuracy} " +
                    $"vs evasion {evasion}, {hitChance}% chance to hit, entropy {player.EvasionEntropy:0}");
            GameEvents.RunPlayerHitAvoided(player, id, m, "evaded", DamagePacket.Empty, now);
            return null;
        }
        // Retail PoE: avoiding a projectile prevents the hit entirely (before Ghost Shrouds, culling, resource/flask
        // loss, ailments, decay/CB, charges, RecordIncomingHitLocked, stun, impale, blind, debuffs/marks).
        if (projectile && PlayerDamageTaken.AvoidsProjectile(StatOf, player.IncomingHitRandom,
            player.RecentEvents.Happened(TakenProjectileDamage, now)))
        {
            if (ServerTrace.Combat)
                Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({m.Label}) projectile avoided");
            GameEvents.RunPlayerHitAvoided(player, id, m, "evaded", DamagePacket.Empty, now);
            return null;
        }
        const int mercenaryDualStrike = 314;
        var fullLifeStrike = a.Effect == mercenaryDualStrike && attackHit
            && CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, stats)
            ? NativeMonsterSkillStats(SkillsFor(player), mercenaryDualStrike, m.Level) : null;
        GainLifeBeforeEnemyHitLocked(player, stats, now);
        uint manaBefore = player.PlayerMana;
        GainManaBeforeEnemyHitLocked(player, stats);
        // Roll the whole monster-mod packet (the Gambler's incoming luck included), then mitigate each component
        // with this hit's one armour decision.
        var hitRolls = HitRollsFor(stats);
        // The King's Mystic Fetishes leave Portent Vapors: 10% increased damage taken per stack from his hits only.
        bool damageSuppressed = MonsterDamageSuppressed(m, now);
        double surgeIgnite = !damageSuppressed && a.Effect == MercenaryFlameSurgeEffect
            ? player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, now) : 0;
        var baseDamage = damageSuppressed ? DamagePacket.Empty : EnemySigilBonus(player, m, MonsterTemporaryHit(m, a, player.IncomingHitRandom,
            nearbyStats: null, altarAura: EldritchAltarAuraStats(player, m, stats, now)), now);
        if (!damageSuppressed && attackHit && !a.Damage.IsZero)
            baseDamage = WithMercenaryRallyingDamage(player.Area, m, baseDamage, now);
        if (!damageSuppressed) baseDamage = ApplyEnemyAttackResources(player.Area, id, m, a, baseDamage, now);
        bool coldElementalHit = !damageSuppressed && a.Effect == MercenaryColdElementalHit;
        var elementalAilments = coldElementalHit ? ElementalHitAilmentsOn(player, now) : ElementalHitAilments.None;
        var elementalStats = coldElementalHit ? NativeMonsterSkillStats(SkillsFor(player), MercenaryColdElementalHit, m.Level) : null;
        if (coldElementalHit) baseDamage = MercenaryElementalHitDamage(baseDamage, elementalStats, elementalAilments);
        if (a.Effect == BossKits.ThrusterEffect && ThrusterBonus(player, now) is > 0 and int bonus)
            baseDamage = baseDamage.Scale(DamageFactor(bonus));
        if (a.DamageMoreVsBurning != 0 && (player.OnBurningGround
            || player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, AreaTime(player)) > 0
            || player.RighteousFire is { } burn && RighteousFireOwnerCurrentLocked(player, burn)))
            baseDamage = baseDamage.Scale(Math.Max(0, 1 + a.DamageMoreVsBurning / 100d));
        int dualStrikeDamage = NativeMonsterStat(fullLifeStrike, Stat.DualStrikeDamagePlusPctFinalAgainstEnemiesOnFullLife);
        if (dualStrikeDamage != 0) baseDamage = baseDamage.Scale(Math.Max(0, 1 + dualStrikeDamage / 100d));
        var map = MapModsOf(player);
        int phaseRunMore = meleeHit && baseDamage[DamageType.Physical].Max > 0
            ? MonsterSkills.PhaseRunMeleeBonus(m, now) : 0;
        // Phase Run empowers the first melee hit that gets through block.
        bool? phaseRunBlocked = phaseRunMore > 0 ? RollBlock() : null;
        if (phaseRunBlocked == false)
        {
            baseDamage = baseDamage.Select((type, range) => type == DamageType.Physical
                ? range.Scale(1 + phaseRunMore / 100d) : range);
            MonsterSkills.ConsumePhaseRunMeleeLocked(player, id, m, now);
        }
        if (!damageSuppressed) baseDamage = ApplyKalandraIncomingDamageMods(baseDamage, stats, attackHit, player);
        var hitDamage = baseDamage;
        if (KingInMists.IsBoss(m.Variety) && player.KingPortentStacks > 0 && now < player.KingPortentUntil)
            hitDamage = hitDamage.Scale(1 + 0.1 * player.KingPortentStacks);
        if (MonsterOutgoingDamageMoreFactor(player, m) is not 1.0 and var mapMonMore)
            hitDamage = hitDamage.Scale(mapMonMore);
        var suppression = spellHit && !a.CannotBeBlockedDodgedOrSuppressed && (map?.Get(Stat.MapPlayerCannotSuppressSpellDamage) ?? 0) == 0
            ? Suppression(player) : default;
        bool RollSuppression() => spellHit && suppression.Chance > 0
            && DamageModel.Suppresses(suppression.Chance, player.IncomingHitRandom, suppression.Lucky, suppression.Unlucky,
                StatOf(Stat.LuckyOrUnluckyEffectsAreInsteadUnexciting) != 0);
        // Vaal Grace needs the suppression outcome before rolling the damage. Other hits keep their ordinary roll order.
        bool suppressionChangesRoll = spellHit && StatOf(Stat.DamageTakenFromSuppressedHitsIsUnlucky) != 0;
        bool suppressed = suppressionChangesRoll && RollSuppression();
        if (suppressed && hitRolls.EnemyDamageExtraRolls >= 0)
            hitRolls = hitRolls with { EnemyDamageExtraRolls = hitRolls.EnemyDamageExtraRolls - 1 };
        int conditionalLightningRolls = StatOf(Stat.EnemiesExtraDamageRollsWithLightningDamageWhileYouAreShocked);
        long lightningRolls = StatOf(Stat.EnemiesExtraDamageRollsWithLightningDamage);
        if (conditionalLightningRolls != 0
            && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, now) > 0)
            lightningRolls += conditionalLightningRolls;
        bool unlucky = BoneFeederHitUnlucky(m, now);
        var rolled = lightningRolls == 0 && !unlucky
            ? hitRolls.RollIncomingHit(hitDamage, player.IncomingHitRandom)
            : RollModifiedMonsterHit(hitDamage, player.IncomingHitRandom, hitRolls,
                ActorScale.Saturate(lightningRolls), unlucky);
        int baseCritPermyriad = MonsterAttackCriticalBase(player, m, a, now);
        long increasedMonsterCrit = (long)StatOf(Stat.BaseEnemyCriticalStrikeChancePlusPctAgainstSelf)
            + 20L * StatOf(Stat.EnemyCriticalStrikeChancePlusPctAgainstSelf20TimesValue);
        if (spellHit) increasedMonsterCrit += m.Effects[Stat.SpellCriticalStrikeChancePlusPct];
        var rolledBeforeModHit = rolled;
        bool cannotCrit = MonsterAttackCannotCrit(player, m, a)
            // Stun Mastery: "Hits against you Cannot be Critical Strikes if you've been Stunned Recently" folds
            // onto this stat. Only hits on the player: minions, totems and effigies use MonsterAttackCannotCrit too.
            || StatOf(Stat.NeverTakeCriticalStrike) != 0
            || StatOf(Stat.CannotBeCritIfYouHaveBeenStunnedRecently) != 0 && player.RecentEvents.Happened(StatConditions.BeenStunned, now)
            || (StatOf(Stat.EnemiesPoisonedByYouCannotDealCriticalStrikes) != 0 && m.Poisons.HasPoisonFrom(player, now));
        int additionalCritical = ActorScale.Saturate((long)PlayerBrittleCriticalChance(player, now)
            + (a.Secondary ? 0 : StatOf(Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf)));
        int increasedCritical = ActorScale.Saturate(increasedMonsterCrit + a.ProjectileFormCriticalIncreasePct
            + BlindedEnemyModifier(player, m, now, Stat.EnemiesYouBlindHaveCriticalStrikeChancePlusPct, reduction: true));
        bool forceCritical = !a.Secondary && StatOf(Stat.AlwaysTakeCriticalStrikes) != 0;
        rolled = MonsterModHitAgainstTarget(m, rolledBeforeModHit, player.PlayerLife, player.PlayerMaxLife, player.IncomingHitRandom, out bool monsterCritical,
            () => SelfCriticalReduction(player, m, now),
            now: now, cannotCrit: cannotCrit,
            additionalCritical: additionalCritical,
            // Overwhelm's aura lowers the multiplier of a monster in it: -30 base_critical_strike_multiplier_+.
            // Assassin's Mark on the player raises it.
            extraCriticalMultiplier: () => ActorScale.Saturate((long)EnemyAuraStatLocked(player, m, here, now,
                Stat.BaseCriticalStrikeMultiplierPlus)
                + StatOf(Stat.EnemyAdditionalCriticalStrikeMultiplierAgainstSelf)),
            baseCritPermyriad: baseCritPermyriad,
            increasedCriticalAgainstTarget: increasedCritical,
            criticalMore: Math.Max(0, 1 + NativeMonsterStat(fullLifeStrike, Stat.DualStrikeCriticalStrikeChancePlusPctFinalAgainstEnemiesOnFullLife) / 100d), forceCritical: forceCritical, damageSuppressed: damageSuppressed);
        // Retail PoE: monster attack crits against players run an independent evasion confirmation roll without
        // advancing evasion entropy; failed confirmation downgrades the critical strike to a normal hit.
        if (monsterCritical && attackHit && !a.GuaranteedAccuracy && !a.CannotBeEvaded && a.Effect != MercenaryVaalGroundSlamEffect && !cannotEvade && hitChance < 100
            && !GameServer.Core.World.EvasionEntropy.ConfirmsCritical(hitChance, player.IncomingHitRandom))
        {
            rolled = MonsterModHitAgainstTarget(m, rolledBeforeModHit, player.PlayerLife, player.PlayerMaxLife, player.IncomingHitRandom, out monsterCritical,
                null, now: now, cannotCrit: true,
                additionalCritical: 0, extraCriticalMultiplier: null,
                baseCritPermyriad: 0, increasedCriticalAgainstTarget: 0,
                forceCritical: false, damageSuppressed: damageSuppressed);
        }
        // The player's passive enemy auras with a conversion: the hit and its ailment base convert alike, so ignite
        // sees the converted damage. Converting does not remove stun, so the hit recovery below reads a.Damage.
        var baseHit = baseDamage.Scale(SpiderOutgoingFactor(m, now) * IntimidateOutgoingFactor(m, now)
            * Math.Max(0, 1 - MistyReflectionDamageTaken(m, now) / 100d));
        rolled = ApplyPlaguebringerEnemyDamageLocked(player, m, rolled, now);
        baseHit = ApplyPlaguebringerEnemyDamageLocked(player, m, baseHit, now);
        var outgoingConversion = EnemyAuraConversionLocked(player, m, here, now, StatOf);
        if (PoisonedPhysicalToChaosPct(m, now) is > 0 and var poisonConversion)
            (outgoingConversion ??= new()).AddGlobal(DamageType.Physical, DamageType.Chaos, poisonConversion);
        if (outgoingConversion is not null)
            (rolled, baseHit) = (MonsterModEffects.ConvertHit(rolled, outgoingConversion),
                MonsterModEffects.ConvertHit(baseHit, outgoingConversion));
        rolled = LimitMonsterHitTypes(rolled, a, m.Effects);
        // Glacial Wave, Sap and Frigid Wake: less/reduced damage dealt scales both the hit and its ailment base.
        double lessened = m.Ailments.ChillDamageDealtFactor(now) * SappedDamageFactor(m, now)
            * SigilEnemyDamageFactor(player, m, now)
            * (ActiveMinionTaunter(player, id, m, now) is not null ? .9 : CompanionTauntedHitAgainstOtherFactor(player, m, now))
            * TauntedEnemyNonTauntTargetFactor(player, m, now);
        if (lessened != 1) baseHit = baseHit.Scale(lessened);
        // Frigid Wake is the exception: its nearby chilled enemy penalty explicitly applies to hits only.
        double hitFactor = lessened * EnemyAuraHitDamageFactorLocked(player, m, here, now);
        if (hitFactor != 1) rolled = rolled.Scale(hitFactor);
        double tauntedAreaFactor = LabBootEnchantMechanics.TauntedEnemyAreaDamageFactor(player, m, a, now, stats);
        if (tauntedAreaFactor != 1) (rolled, baseHit) = (rolled.Scale(tauntedAreaFactor), baseHit.Scale(tauntedAreaFactor));
        double eleAuraFactor = EnemyAuraElementalDamageFactorLocked(player, m, here, now);
        if (eleAuraFactor < 1)
        {
            rolled = rolled.Select((type, range) => DamageTypes.IsElemental(type) ? range.Scale(eleAuraFactor) : range);
            baseHit = baseHit.Select((type, range) => DamageTypes.IsElemental(type) ? range.Scale(eleAuraFactor) : range);
        }
        // Damage taken as shifts the hit's types before any mitigation. Chill, freeze and shock read the shifted damage
        // taken; ignite still reads the damage dealt (baseHit), as the wiki's Damage taken as says.
        // Then each type taken may be avoided, and ignite reads only the damage dealt that lands.
        if (!suppressionChangesRoll) suppressed = RollSuppression();
        // "when you Suppress Spell Damage from a Unique Enemy" (Loyalty Tattoo of Ahuana).
        if (suppressed && m.Rarity == MonsterRarity.Unique && player.PlayerLife > 0)
            LoyaltySuppressedHitLocked(player, stats);
        // Excommunicate restricts damage the monster deals, before the player shifts damage taken.
        if (m.ExcommunicatedUntil > now)
        {
            rolled = rolled.Select((type, range) => type == DamageType.Chaos ? default : range);
            baseHit = baseHit.Select((type, range) => type == DamageType.Chaos ? default : range);
        }
        var shifted = PlayerDamageTaken.Shift(rolled, StatOf);
        // Projectile avoidance already ran before the hit; roll only per-type/Elusive damage avoidance here.
        var taken = PlayerDamageTaken.Avoid(shifted, StatOf, player.IncomingHitRandom, out var avoided, ElusiveAvoidPct(player));
        baseHit = PlayerDamageTaken.Landed(baseHit, StatOf, avoided);
        var mitigated = hitRolls.MitigateIncomingHit(taken, type =>
            new DamageModel.ResistanceValue(Resistance(player, type), MaxResistance(player, type),
                Penetration: PlayerResistanceCannotBePenetrated(stats, type) ? 0 : Math.Max(0, MonsterPenetration(m.Effects, type))), player.IncomingHitRandom);
        var immune = PlayerImmunities(player, stats);
        // Uncharged attacks keep the ordinary block draw position.
        bool blocked = phaseRunBlocked ?? RollBlock();
        bool RollBlock()
        {
            if (a.Secondary || a.CannotBeBlockedDodgedOrSuppressed) return false;
            int blockChance = PlayerBlockChanceAgainst(player, m, stats, map, now, a.Spell, projectile, attackHit);
            return RollPlayerBlock(player, blockChance, stats, now, a.Spell);
        }
        int overwhelmChance = m.Effects[Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance];
        bool ignorePhysicalReduction = overwhelmChance > 0 && mitigated[DamageType.Physical].Min > 0
            && GameServer.Core.World.RandomRolls.Chance(overwhelmChance, 100, player.IncomingHitRandom);
        int ArmourPercent(DamageType type) => type == DamageType.Physical && ignorePhysicalReduction ? 0
            : PlayerHitMitigation.ArmourPercent(player.Pools, type, StatOf);
        bool ArmourRelevant(DamageType type, GameServer.Core.World.DamageRange range) =>
            !immune.Contains(type) && Math.Round(range.Min) > 0 && ArmourPercent(type) > 0;
        bool nonPhysicalArmour = mitigated.Components.Any(c => c.Type != DamageType.Physical && ArmourRelevant(c.Type, c.Range));
        bool armourRelevant = nonPhysicalArmour || ArmourRelevant(DamageType.Physical, mitigated[DamageType.Physical]);
        var armour = IncomingArmourLocked(player, !blocked && armourRelevant, priorContacts, stats, projectile, nonPhysicalArmour);
        if (attackHit && (a.Ranged || projectile))
            armour = WithRangedHitArmour(armour, stats, ranged: true);
        int rawDamage = (int)Math.Round(taken[DamageType.Physical].Min);
        int damage = 0, chaosDamage = 0, physicalDamage = 0;
        int unblockedDamage = 0, unblockedPhysical = 0;
        var suppressedAway = DamagePacket.Empty;
        bool reportSuppressed = GameEvents.PlayerHitAvoided.Any;   // built only for a subscriber
        // Per type, what a blocked hit would have dealt after mitigation (and suppression), and after Fortification
        // below;
        // built only for a PlayerHitAvoided subscriber (the only event that carries it).
        var unblockedLanded = DamagePacket.Empty;
        bool reportUnblocked = blocked && GameEvents.PlayerHitAvoided.Any;
        int[]? unblockedByType = reportUnblocked ? new int[5] : null;
        bool elementalHeals = StatOf(Stat.BaseElementalDamageHeals) != 0;
        var ailmentTaken = DamagePacket.Empty;
        int sourceTakenPct = ActorScale.Saturate((long)DamageTakenFromBlindedPct(player, id, stats)
            + DamageTakenFromMonster(m, stats) + NearbyAllyDamageTaken(player, here, now));
        if (StatOf(Stat.DamageTakenPlusPctOnLowLife) is int lowLifeTaken and not 0
            && CriticalOnLowLife(player.PlayerLife, player.PlayerMaxLife, stats))
            sourceTakenPct = ActorScale.Saturate((long)sourceTakenPct + lowLifeTaken);
        if ((attackHit && StatOf(Stat.IsIntimidated) != 0) || (spellHit && StatOf(Stat.IsUnnerved) != 0))
            sourceTakenPct = ActorScale.Saturate((long)sourceTakenPct + HitDebuffTakenPct);
        if (spellHit && StatOf(Stat.SpellDamageTakenPlusPctFromBlindedEnemies) is int blindedSpell and not 0
            && Blinded(player, id, now))
            sourceTakenPct = ActorScale.Saturate((long)sourceTakenPct + blindedSpell);
        int opportunistic = StatOf(Stat.DamageTakenPlusPctIfThereAreAtLeast2RareOrUniqueEnemiesNearby);
        double opportunisticFactor = opportunistic != 0 && !AtMostOneRareEnemy(player, now)
            ? DamageFactor(opportunistic) : 1;
        double focalPointFactor = FocalPointNearMarkedFactor(player, m, now, StatOf);
        // Use prior hits for the incoming modifiers and stun check before recording this hit.
        bool hitRecently = player.RecentEvents.Happened(StatConditions.BeenHit, now);
        int pantheonElemTakenPct = hitRecently
            ? StatOf(Stat.ElementalDamageTakenPlusPctIfBeenHitRecently)
            : StatOf(Stat.ElementalDamageTakenPlusPctIfNotHitRecently);
        bool isAreaHit = areaHit || a.AreaRadius > 0 || a.Projectile is { AreaRadius: > 0 } || a.Projectile is { Lobbed: true };
        bool halfAreaDamage = isAreaHit && StatOf(Stat.TakeHalfAreaDamageFromHitPctChance) is int halfAreaChance and > 0
            && GameServer.Core.World.RandomRolls.Chance(halfAreaChance, 100, player.IncomingHitRandom);
        int areaTaken = isAreaHit ? StatOf(Stat.AreaDamageTakenFromHitsPlusPct) : 0;
        bool lessAreaDamage = isAreaHit && StatOf(Stat.VirtualTake20PctLessAreaDamageFromHitsPctChance) is > 0 and var lessChance
            && GameServer.Core.World.RandomRolls.Chance(lessChance, 100, player.IncomingHitRandom);
        double areaFactor = (halfAreaDamage ? 0.5 : 1.0) * (lessAreaDamage ? 0.8 : 1.0);
        double reservationFactor = ReservationHitTakenFactor(player, m, now, StatOf) * RavenousTakenFactor(player, m);
        double windDancer = WindDancerHitFactor(player, attackHit, now, stats) * InfusedChannellingHitFactor(player, now);
        int beastFlat = StatOf(Stat.PhysicalDamageTakenPlusVsBeasts);
        int beastFinal = StatOf(Stat.DamageTakenPlusPctFromBeastsFinal);
        bool fromBeast = (beastFlat != 0 || beastFinal != 0) && m.Variety is { } beast && MonsterModRolls.HasVarietyTag(beast.Row, "beast");
        int beastPhysicalTaken = fromBeast ? beastFlat : 0;
        double beastFactor = fromBeast ? DamageFactor(beastFinal) : 1;
        double spellTakenFinal = spellHit && StatOf(Stat.RareMonsterModSpellDamageTakenPlusPctFinal) is int spellFinal and not 0
            ? Math.Max(0, 1.0 + spellFinal / 100.0) : 1.0;
        double weightedExchangeFactor = StatOf(Stat.KeystoneAbyssSearching) != 0 ? (monsterCritical ? .7 : 1.15) : 1;
        int physReduction = reduction.Physical;
        if (StatOf(Stat.AdditionalPhysicalDamageReductionPctVsAbyssalMonsters) is int abyssalPdr and not 0 && IsAbyssalMonster(m))
            physReduction = ActorScale.Saturate((long)physReduction + abyssalPdr);
        foreach (var (type, range) in mitigated.Components)
        {
            int value = immune.Contains(type) ? 0 : (int)Math.Round(range.Min);
            value = PlayerHitMitigation.AfterResistance(player.Pools, type, value,
                ignorePhysicalReduction ? 0 : physReduction, reduction.Elemental, armour.ArmourFor(type),
                ArmourPercent(type),
                imbalancedGuard: StatOf(Stat.KeystoneSacredBastion) != 0,
                overwhelm: type == DamageType.Physical ? m.Effects[Stat.EnemyPhysReductionPctPenaltyVsHit] : 0);
            // Flat damage taken after resistance and armour, then the multipliers: the increased damage taken adds to the
            // shock's, and a blocked hit deals only its share (PlayerDamageTaken). Monster hits are attacks, and melee
            // unless ranged.
            if (!immune.Contains(type))
            {
                value = Math.Max(0, ActorScale.Saturate((long)value + PlayerDamageTaken.Flat(type, attack: attackHit, StatOf)
                    + (type == DamageType.Physical ? beastPhysicalTaken : 0)));
                if (spellHit && StatOf(Stat.SpellDamageTakenPlusPerBarkskinStack) is int perBark and not 0
                    && StatOf(Stat.CurrentBarkskinStacks) is int barkStacks and > 0)
                    value = Math.Max(0, value + perBark * barkStacks);
            }
            if (type == DamageType.Physical)
                value = WardBreakEffects.RangedPhysical(value, attackHit && (a.Ranged || projectile), StatOf);
            int extraTakenPct = sourceTakenPct + (DamageTypes.IsElemental(type) ? pantheonElemTakenPct : 0);
            double prideFactor = type == DamageType.Physical && value > 0 ? MonsterPrideTakenFactorLocked(player, here, now) : 1;
            double unblockedRaw = value * prideFactor * PlayerAilmentDamageTakenFactor(player, now,
                    extraTakenPct + areaTaken + PlayerDamageTaken.IncreasedPct(type, melee: meleeHit, StatOf, spell: spellHit, projectile: projectile))
                * reservationFactor * ReservationTypedHitTakenFactor(player, type, now, StatOf) * windDancer * opportunisticFactor
                * spellTakenFinal * focalPointFactor * beastFactor * PlayerDamageTaken.TypedFinalFactor(type, StatOf) * areaFactor
                * weightedExchangeFactor;
            value = (int)Math.Round(unblockedRaw * (blocked ? PlayerDamageTaken.BlockedPct(type, StatOf) / 100.0 : 1));
            int unblockedValue = blocked ? (int)Math.Round(unblockedRaw) : value;
            // Suppression prevents calculated damage. Armour must see the unsuppressed hit, and flat taken damage
            // belongs to that hit too (as in the synthetic spell-hit path).
            if (suppressed)
            {
                int beforeSuppression = value;
                value = DamageModel.Suppress(value, suppression.Effect);
                if (reportSuppressed) suppressedAway = suppressedAway.Add(type, new(beforeSuppression - value,
                    beforeSuppression - value));
                if (blocked) unblockedValue = DamageModel.Suppress(unblockedValue, suppression.Effect);
            }
            if (unblockedByType is not null && unblockedValue > 0) unblockedByType[(int)type] += unblockedValue;
            ailmentTaken = ailmentTaken.Add(type, new(value, value));
            if (type == DamageType.Chaos) chaosDamage += value;
            if (type == DamageType.Physical)
            {
                physicalDamage += value;
                if (blocked) unblockedPhysical += unblockedValue;
            }
            damage += value;
            if (blocked && !(elementalHeals && DamageTypes.IsElemental(type))) unblockedDamage += unblockedValue;
        }
        damage = FortificationDamageTakenLocked(player, damage, now, stats);
        int fireDamage = FortificationDamageTakenLocked(player, (int)ailmentTaken[DamageType.Fire].Min, now, stats);
        chaosDamage = FortificationDamageTakenLocked(player, chaosDamage, now, stats);
        physicalDamage = Math.Min(FortificationDamageTakenLocked(player, physicalDamage, now, stats), Math.Max(0, damage - chaosDamage));
        if (blocked)
        {
            unblockedDamage = FortificationDamageTakenLocked(player, unblockedDamage, now, stats);
            unblockedPhysical = Math.Min(FortificationDamageTakenLocked(player, unblockedPhysical, now, stats), unblockedDamage);
        }
        // The per-type values the blocked report carries take Fortification as the hit's total does: their sum is the
        // equivalent unblocked hit after it, shared out by type (largest remainders), so the two always agree.
        if (unblockedByType is not null) unblockedLanded = FortifiedPerType(player, unblockedByType, now, stats);
        if (meleeHit && damage > 0 && !player.Immune && StatOf(Stat.BaseCannotBeDamaged) == 0)
        {
            int before = damage; damage = GolemSafeguardLocked(player, damage, now);
            chaosDamage = (int)((long)chaosDamage * damage / before);
            physicalDamage = (int)((long)physicalDamage * damage / before);
            fireDamage = (int)((long)fireDamage * damage / before);
        }
        if (damage > 0)
        {
            int full = damage;
            damage = GameEvents.AdjustIncomingDamage(player, damage);
            chaosDamage = (int)Math.Round((double)chaosDamage * damage / full);
            physicalDamage = Math.Min((int)Math.Round((double)physicalDamage * damage / full), Math.Max(0, damage - chaosDamage));
            fireDamage = (int)Math.Round((double)fireDamage * damage / full);
        }
        // Untiring & Divine Shield: avoidance, suppression and what a block keeps out count as prevented; damage taken as another type does not.
        double preventedPhysical = shifted[DamageType.Physical].Min - physicalDamage;
        PreventedDamageOf(player).Add(now, preventedPhysical);
        RecordDivineShieldPreventedLocked(player, now, preventedPhysical, stats);
        // Players exclude blocked on-hit effects even when a fraction of the damage passes through.
        if (!blocked && attackHit)
        {
            m.HitPlayerAt = now;
            MonsterAttackHits.GetOrCreateValue(m)[player] = now;
            if (!baseHit.IsZero) ApplyMercenaryStrikeContact(player, id, m, a, player.Id, here, now, sequence);
            if (coldElementalHit && a.AreaRadius <= 0 && !baseHit.IsZero)
                ReleaseMercenaryElementalHit(player, id, m, a, player.Id, here, sequence, elementalStats, elementalAilments);
            if (a.Effect == MercenaryPestilentStrike && !baseHit.IsZero)
                MarkMercenaryPestilentVictim(player, player, player.Id, RecipientEffectTime.Rate(1, StatOf), id, m, now);
        }
        if (StatOf(Stat.BaseElementalDamageHeals) != 0)
        {
            int elemental = Math.Max(0, damage - physicalDamage - chaosDamage);
            RecoverElementalDamageAsLife(player, elemental, StatOf);
            damage -= elemental;
            ailmentTaken = ailmentTaken.Select((type, range) => DamageTypes.IsElemental(type) ? default : range);
        }
        if (m.Hostile && damage > 0 && HasFrostShieldZones(player))
        {
            int kept = AbsorbFrostShield(player, player.Walk.Position(now), m.Walk.Position(now), damage, now);
            chaosDamage = (int)((long)chaosDamage * kept / damage);
            physicalDamage = (int)((long)physicalDamage * kept / damage);
            fireDamage = (int)((long)fireDamage * kept / damage);
            damage = kept;
        }
        if (m.Hostile && !m.Dead && m.Life > 0 && damage > 0 && StatOf(Stat.EnemyZeroElementalResistanceWhenHit) != 0)
            foreach (var (type, range) in ailmentTaken.Components)
                if (range.Min > 0 && DamageTypes.IsElemental(type))
                {
                    var zero = m.ZeroElementalResistanceUntil ??= new double[Enum.GetValues<DamageType>().Length];
                    zero[(int)type] = Math.Max(zero[(int)type], now + 4);
                }
        if (blocked)
        {
            RecoverOnBlockLocked(player, stats, now, attackHit, attacker: m);
            if (player.PlayerLife > 0 && !m.Dead && StatOf(Stat.BlockCausesMonsterFleePct) is > 0 and var chance)
                TryFleeFromHitLocked(player, m, player.Walk.Position(now), chance, now);
        }
        // Ghost Dance: when Hit, lose 1 Ghost Shroud to recover ES equal to 3% of Evasion Rating before taking the hit.
        if (!blocked) ConsumeGhostShroudOnHitLocked(player, now, stats);
        // Retail PoE: having > 0 Energy Shield at the time of the hit grants 50% chance to avoid stun,
        // even if the hit depletes Energy Shield to 0.
        bool hadEnergyShield = player.EnergyShield.Current > 0
            && StatOf(Stat.KeystoneEldritchBattery) == 0
            && StatOf(Stat.VirtualEnergyShieldProtectsMana) == 0;
        long lifeBefore = player.PlayerLife;
        int lifeDamage = DamagePlayerHitFrom(player, physicalDamage, Math.Max(0, damage - physicalDamage - chaosDamage), chaosDamage,
            now, stats, ailmentTaken, attacker: id, enemyHit: m.Hostile, reportHit: GameEvents.MonsterHitTaken.Any,
            out var report, lifeAndShieldRecoup: true, recoupSuppressed: suppressed, blocked: blocked, recoupCritical: monsterCritical);
        player.PlayerLife = (uint)Math.Max(0, lifeBefore - lifeDamage);
        if (player.PlayerLife > 0 && report.LifeLeech > 0)
            ApplyOwnedLeechLocked(player, LeechOf(player), report.LifeLeech, 0, now);
        // Culling Strike from the monster: map_kill_enemy_on_hit_if_under_20%_life ("Monsters Kill things with 20% or
        // lower Life on Hit", MapModApply) kills a player the hit leaves at 20% of maximum Life or lower; not a /god.
        if (!blocked && player.PlayerLife > 0 && !player.Immune && m.Effects[Stat.KillEnemyOnHitIfUnder20PctLife] > 0
            && (long)player.PlayerLife * 5 <= player.PlayerMaxLife)
            player.PlayerLife = 0;
        if (!blocked)
        {
            ApplyEqualisingHitLocked(player, m);
            long hitVines = m.Effects[Stat.AddXGraspingVinesOnHit];
            if (m.Effects[Stat.AttachVinesToDefenderOnHitPctChance] is > 0 and var vineChance
                && GameServer.Core.World.RandomRolls.Chance(vineChance, 100, player.IncomingHitRandom)) hitVines++;
            if (hitVines > 0) AddHitGraspingVinesLocked(player, (int)Math.Min(hitVines, 10), now);
            ApplyCurrentResourceLossOnHitLocked(player, m);
            if (player.PlayerLife > 0)
            {
                ApplyMonsterManaRemovalLocked(player, m);
                if (GameServer.Core.World.RandomRolls.Chance(m.Effects[Stat.RemoveFlaskEffectsOnHitPct], 100, player.IncomingHitRandom))
                    EndFlaskEffectsOnMonsterHitLocked(player, now);
                QueueMonsterFlaskChargeLossLocked(player, m);
                ApplyMonsterFlaskDrainLocked(player, m, now);
            }
        }
        if (spellHit && StatOf(Stat.SpellHitsAgainstYouInflictPoisonPct) is int spellPoison and not 0)
            stats = new Dictionary<uint, int>(stats)
            {
                [Stat.ChanceToBePoisonedPct] = ActorScale.Saturate((long)StatOf(Stat.ChanceToBePoisonedPct) + spellPoison),
            };
        if (player.PlayerLife == 0 && !damageSuppressed)
            QueueMercenaryHeraldKill(player, id, m, player.Id, here, now, lifeDamage - lifeBefore,
                player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Freeze, now) > 0);
        TrimLeechLocked(player);
        // The enemy must already be bleeding or have the required stacks before this hit applies its own.
        int conditionalMaim = blocked ? 0 : ConditionalMonsterMaimChance(player, a, m.Effects, now);
        // Snapshot before this hit applies freeze or takes the victim across the low-life threshold.
        var incomingAilments = IncomingHitAilments(player, m, a, (uint)lifeBefore, stats, now);
        bool preventDamagingAilments = !blocked && BlindedEnemyModifier(player, m, now,
            Stat.EnemiesBlindedByYouCannotInflictDamagingAilments, reduction: false) != 0;
        if (preventDamagingAilments) incomingAilments = incomingAilments with { NeverIgnite = true };
        double dotAuraFactor = EnemyAuraDotDamageFactorLocked(player, m, here, now)
            * Math.Max(0, 1 + m.Effects[Stat.DeliriumAuraDamageOverTimePlusPctFinal] / 100d);
        double dotFactor = dotAuraFactor * a.DamagingAilmentFactor;
        var dotBaseHit = dotFactor != 1 ? baseHit.Scale(dotFactor) : baseHit;
        // Retail PoE: suppressing a spell also reduces damaging ailments (ignite, bleed, poison) inflicted by that hit.
        double suppressionAilmentFactor = suppressed ? Math.Max(0, 100.0 - Math.Max(0, suppression.Effect)) / 100.0 : 1.0;
        var ailmentBaseHit = suppressionAilmentFactor < 1 ? dotBaseHit.Scale(suppressionAilmentFactor) : dotBaseHit;
        if (m.Hostile && !blocked && player.PlayerLife > 0 && !player.Immune && !InGracePeriod(player)
            && AilmentBearerLocked(player, player.Id, here) is { } bearer)
            RedirectHitAilmentsLocked(player, bearer, id, m, a, PlayerDamageTaken.Landed(rolled, StatOf, avoided), dotBaseHit,
                monsterCritical, isAreaHit, a.ProjectileContact);
        else if (!BlockedByCursedEnemyAilmentImmunity(m, stats, now) && !IsMonsterExtinguished(m, now)
            && !MonsterSuppressedByLinkBeamLocked(player, m, stats, now)
            && CanInflictAilmentFromSpellHit(suppressed, stats))
        {
            var takenForAilments = ailmentTaken.Select((_, r) =>
                new(FortificationDamageTakenLocked(player, (int)r.Min, now, stats), FortificationDamageTakenLocked(player, (int)r.Max, now, stats)));
            var alternateEffects = IncomingAlternateEffects(player, m, incomingAilments, now);
            ApplyPlayerAilmentsLocked(player, ailmentBaseHit, takenForAilments,
                monsterCritical, blocked, now, stats, incomingAilments, source: id);
            AlternateAilmentsOnPlayerLocked(player, m, takenForAilments,
                blocked, now, stats, incomingAilments, monsterCritical, attackHit, alternateEffects);
        }
        if (!preventDamagingAilments)
            ApplyMonsterDamagingAilmentsLocked(player, id, m, ailmentBaseHit, blocked, now, attack: attackHit, prepared: stats,
                skillPoisonChance: a.PoisonChance, skillPoisonSeconds: a.PoisonSeconds, critical: monsterCritical,
                skillAlwaysBleeds: a.AlwaysBleedsOnHit, skillStats: a.Ailments.SourceStats,
                spell: spellHit, melee: meleeHit, skillBleedChance: a.BleedChanceOnHitPct);
        if (!damageSuppressed)
        {
            ApplyMonsterDecayLocked(player, id, m, blocked, now, stats);
            ApplyCorruptedBloodOnHit(player, a, dotBaseHit, blocked, now, stats);
            if (m.Hostile && !blocked && m.Effects[Stat.CorruptedBloodOnHitNumStacks] > 0)
                ApplyCorruptedBloodOnHit(player, CorruptedBloodOnHit.From(key => m.Effects[key]), dotBaseHit, false, now, stats);
        }
        if (!blocked && m.Hostile && GameServer.Core.World.RandomRolls.Chance(m.Effects[Stat.ConsecratedGroundOnHit], 100, player.IncomingHitRandom))
            QueueMonsterConsecration(player.Area, id, here);
        // Monster on-hit charge gains (of Frenzy, of Power, species charge-on-hit, of Enervation).
        MonsterChargesOnHitDealtLocked(player, id, m, spellHit, blocked, now, player.IncomingHitRandom, a.EnduranceChargeOnHitPct);
        MonsterHitRulesLocked(player, id, m, spellHit, monsterCritical, blocked, meleeHit, now);
        if (!blocked && (a.GrantsFrenzyOnHit || !damageSuppressed && a.FrenzyChargeOnHitPct > 0
            && GameServer.Core.World.RandomRolls.Chance(a.FrenzyChargeOnHitPct, 100, player.IncomingHitRandom)))
            GrantMonsterChargeLocked(player.Area, id, m, ChargeType.Frenzy, now);
        if (!blocked && StatOf(Stat.CannotHaveLifeLeechedFrom) == 0)
        {
            int elemental = Math.Max(0, damage - physicalDamage - chaosDamage);
            // Warlord's Mark: an attack hit on the marked player leeches a part of its damage, whatever the type.
            int marked = attackHit ? Math.Max(0, StatOf(Stat.LifeLeechOnAnyDamageWhenHitByAttackPermyriad)) : 0;
            LeechFromMonsterHit(m, now, damage, attackHit ? physicalDamage : 0, physicalDamage, elemental,
                KalandraEnemyHitLeech(player, stats, attackHit, physicalDamage, chaosDamage, elemental, ailmentTaken)
                    + Math.Max(0, damage) * (marked / 10_000d));
        }
        // Poacher's Mark: an attack hit on the marked player gives the attacker life. It is not leech.
        if (!blocked && attackHit && StatOf(Stat.LifeGrantedWhenHitByAttacks) is > 0 and var granted)
            GainMonsterLifeOnHitLocked(player.Area, id, m, granted);
        if (!blocked)
        {
            const int mercenarySoulrendOfReaping = 10416;
            if (spellHit && a.Effect == mercenarySoulrendOfReaping && damage > 0
                && StatOf(Stat.CannotHaveEnergyShieldLeechedFrom) == 0)
            {
                var spell = NativeMonsterSkillStats(SkillsFor(player), mercenarySoulrendOfReaping, m.Level);
                double amount = damage * (NativeMonsterStat(spell, Stat.BaseEnergyShieldLeechFromSpellDamagePermyriad) / 10_000d)
                    * Math.Max(0, 1 - StatOf(Stat.ResistEnergyShieldLeechPct) / 100d);
                GrantMonsterShieldLeechLocked(m, now, amount);
            }
        }
        foreach (var received in GameEvents.HitReceived.For(player)) received(player, m, a, blocked);
        RecordIncomingHitLocked(player, stats, now, spellHit, blocked, suppressed, lifeDamage, damage > 0, monsterCritical,
            projectile: projectile, attack: attackHit, attacker: m, fireDamage: Math.Clamp(fireDamage, 0, Math.Max(0, damage)),
            physicalDamage: Math.Max(0, physicalDamage));
        BarkskinOnEnemyHitLocked(player, attackHit, spellHit, now, stats);
        if (!ItemEffectRules.Enabled)
        {
            if (blocked) ItemCursesOnBlockLocked(player, m, now, stats, spellHit, projectile, meleeHit);
            RandomHexWhenHitLocked(player, m, now, stats);
        }
        GameEvents.RunMonsterHitPlayer(player, id, m, now);
        if (attackHit && !blocked && !damageSuppressed)
        {
            MercenaryRelicOnAttackHitLocked(player, m, now);
            GainEnemyTraumaLocked(player, id, m, a, now);
            GainMercenaryChainRage(player, id, m, a, player.Id, here, now);
        }
        if (suppressed) GameEvents.RunPlayerHitAvoided(player, id, m, "suppressed", suppressedAway, now);
        if (blocked) GameEvents.RunPlayerHitAvoided(player, id, m, "blocked", unblockedLanded, now);
        if (report.Taken is { } hitTaken)
            GameEvents.RunMonsterHitTaken(new(player, id, m, shifted, hitTaken, report.Damage, blocked, now));
        int debilitateMs = StatOf(Stat.DebilitateWhenHitMs);
        if (suppressed) debilitateMs = Math.Max(debilitateMs, StatOf(Stat.DebilitateEnemiesForXMillisecondsWhenSuppressingTheirSpell));
        if (debilitateMs > 0 && m.Hostile && !m.Dead && m.Life > 0)
            ApplyDebilitateLocked(player, id, m, now, debilitateMs / 1000d);
        if (suppressed) OnSuppressedEnemySpellLocked(player, m, stats, now);
        if (suppressed && player.PlayerLife > 0 && StatOf(Stat.EnergyShieldRechargesOnSuppressPct) is int rechargeChance and > 0
            && GameServer.Core.World.RandomRolls.Chance(rechargeChance, 100, player.IncomingHitRandom))
            player.EnergyShield.StartRecharge(now, StatOf);
        RecentHitLifeLossOnHitLocked(player, now);
        UnhingedHitRecoveryLocked(player, now, stats);
        // Brine Bound: a hit that lands, blocked too (blocking keeps the defender's when-hit effects, wiki
        // Blocking), may freeze its monster for 1 s. Its own random keeps the incoming hit's draws in order.
        if (GameServer.Core.World.RandomRolls.Chance(StatOf(Stat.ChanceToFreezeEnemiesFor1SecondWhenHitPct), 100, AreaRng(player)))
            InflictedLocked(player, m, m.Ailments.Freeze(1, now, StatOf, name => m.Effects[name],
                AilmentArea(StatOf, _ => 0, spell: false), new(0, 0, StatOf(Stat.EnemiesChillAsUnfrozen) != 0 ? 30 : 0)));
        AilmentsWhenHitLocked(player, m, StatOf, blocked, now, AreaRng(player));
        if (StatOf(Stat.BlindEnemiesWhenHitPctChance) is > 0 and var blindAttackerChance)
            InflictMonsterBlind(player, id, m, now, (blindAttackerChance, StatOf(Stat.BlindEffectPlusPct), BlindSeconds(StatOf)),
                AreaRng(player), ownerStats: stats);
        ReservationWhenHitLocked(player, id, m, blocked, now);
        OnPlayerHitAscendancyLocked(player, now, stats, (uint)lifeBefore);
        if (player.PlayerLife > 0 && StatOf(Stat.DamageTakenPlusPctToAnElementFor4SecondsWhenHitByDamageFromAnElement) != 0)
            ElementalAdaptationOnHitLocked(player, ailmentTaken, now, stats);
        if (player.PlayerLife == 0) { ClearIncomingHitTriggers(player); player.InvalidateIncomingHits(); ClearWardBreakOnDeath(player); }
        RecordHardcoreDeath(player);
        if (player.PlayerLife > 0)
        {
            TriggerGloveEnchantsWhenHitLocked(player, now, id, incomingCritical: monsterCritical);
            TriggerItemElementalWhenHitLocked(player, now, id);
            TryTriggerShadeFormWhenHitLocked(player, now);
            CreateTarGroundWhenHitLocked(player, stats, now, monsterCritical);
            if (blocked)
            {
                TriggerShieldShatterOnBlockLocked(player, now);
                if (attackHit) ApplyLightningReturnOnBlockLocked(player, id, m, stats, now);
                CreateTarGroundOnBlockLocked(player, stats, now);
            }
        }
        // Retail PoE melee thorns (*_damage_to_return_to_melee_attacker): reflected flat damage to melee attackers on hit,
        // including blocked hits; mitigated by monster PDR/resistances; cannot crit, inflict ailments or re-reflect.
        if (meleeHit)
        {
            int reflectPct = map?.Get(Stat.MapMeleePhysicalDamageTakenPctToDealToAttacker) ?? 0;
            int reflected = ActorScale.Saturate((long)report.PhysicalBeforeResources * Math.Max(0, reflectPct) / 100);
            ApplyMeleeThornsToMonsterLocked(player, id, m, stats, now, reflectedPhysical: reflected);
            if (physicalDamage > 0)
                ApplyMeleePhysicalReflectToAttackerLocked(player, id, m, physicalDamage, stats, now);
        }
        bool spirit = m.Rarity == MonsterRarity.Unique
            && SpiritChieftainsWhenHitLocked(player, stats, blocked, monsterCritical, Math.Max(0, lifeBefore - player.PlayerLife));
        PlayerRecoveryIntent? recovery = null;
        bool stunningHit = false;
        bool alwaysStun = a.AlwaysStuns || m.Effects[Stat.AlwaysStun] > 0
            || !blocked && damage > 0 && GameServer.Core.World.RandomRolls.Chance(m.Effects[Stat.BaseChanceToStunPct], 100, player.IncomingHitRandom);
        int stunDamage = blocked ? unblockedDamage : damage;
        int stunPhysical = blocked ? unblockedPhysical : physicalDamage;
        if (!a.CannotStun && player.PlayerLife > 0 && (stunDamage > 0 || alwaysStun))
        {
            double physShare = stunDamage > 0 ? Math.Clamp((double)stunPhysical / stunDamage, 0.0, 1.0) : 0.0;
            bool onlyPhysical = stunDamage > 0 && stunPhysical >= stunDamage;
            int extraAvoidStun = 0;
            // AvoidStunPctWhileChannelling and AvoidStunPctWhileHoldingShield are folded into avoid_stun_% by fx_modifiers.
            if (StatOf(Stat.AvoidStunPctFor4SecondsOnKill) is > 0 and var killAvoid
                && player.RecentEvents.Happened(StatConditions.KilledEnemy, now))
                extraAvoidStun += killAvoid;
            var hitContext = new PlayerHitRecovery.HitContext(
                Melee: meleeHit,
                PhysicalShare: physShare,
                Attack: attackHit,
                Spell: spellHit,
                Suppressed: suppressed,
                OnlyPhysical: onlyPhysical,
                Blocked: blocked,
                HasCurrentEnergyShield: hadEnergyShield,
                AlwaysStun: alwaysStun)
            {
                MaximumEnergyShield = player.EnergyShield.Maximum,
                MaximumMana = player.Pools.Mana,
                AttackerStunThresholdReductionPct = m.Effects[Stat.BaseStunThresholdReductionPlusPct],
                ExtraAvoidStunPct = ActorScale.Saturate((long)extraAvoidStun
                    + SnipeStunAvoidance(player, StatOf(Stat.AvoidStunPctWhileChannelingSnipe))),
                HitRecently = hitRecently,
            };
            recovery = CommitIncomingPlayerHitRecoveryLocked(player, stunDamage, now, id, hitContext, stats,
                a.StunDurationIncrease + m.Effects[Stat.BaseStunDurationPlusPct], out stunningHit);
        }
        else if (WardBreakEffects.StunRecoverySource is var turtle && stats.GetValueOrDefault(turtle) > 0)
            Console.WriteLine($"[gateway] Turtle Shell hit ineligible: block={blocked}, ranged={a.Ranged}, "
                + $"alive={player.PlayerLife > 0}, damage={stunDamage}, types={string.Join(',', a.Damage.Components.Select(c => c.Type))}");
        // Unfaltering: recovers life only from actual stunning hits, never from block recovery or while stun-immune.
        if (!blocked && stunningHit && StatOf(Stat.DamageTakenPctRecoveredAsLifeFromStunningHits) is > 0 and var recoverPct
            && !LifeRecovery.NonLeechBlocked(StatOf))
        {
            double carry = 0;
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, (long)damage * recoverPct / 100, ref carry);
            TrimLeechLocked(player);
        }
        if (!blocked && player.PlayerLife > 0)
            IncomingImpaleContactLocked(player, id, m, attackHit, rolled[DamageType.Physical].Min, now, here, stats,
                a.Effect == MercenaryLancingSteel ? NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player),
                    MercenaryLancingSteel, m.Level), Stat.AttacksImpaleOnHitPctChance) : 0);
        uint life = player.PlayerLife;
        RageWhenHitLocked(player);
        int blindChance = m.Effects[Stat.GlobalChanceToBlindOnHitPct] + a.BlindChance;
        if (!blocked && player.PlayerLife > 0 && blindChance > 0
            && (blindChance >= 100 || player.IncomingHitRandom.Next(100) < blindChance))
            InflictPlayerBlind(player, 4 * Math.Max(0, 1 + m.Effects[Stat.BlindDurationPlusPct] / 100d),
                m.Effects[Stat.BlindEffectPlusPct], stats);
        if (!blocked && meleeHit && !player.Immune)
            ArmYorishiIcePrison(player, id, m, a, here);
        // The hit packet carries this outcome's presentation and is processed at once (kind 3): 0x4000 particles,
        // 0x0200 main hand, 0x0001 blood, 0x0040 blocked, 0x0020 critical, code = the largest damage component.
        // The 3.29.3b decode (action-hit-packet-3.29.3b.md §§1–4) shows kind 2 only queues the package until an
        // action with that sequence consumes it, which 0xffff never guarantees, and that 0x0400 asks the client for
        // its own stun roll; the player's recovery is the authoritative 0x1d1 (SendPlayerHitRecovery).
        ushort hitFlags = MonsterHitFlags(blocked, monsterCritical);
        byte hitKind = 0x03, hitAngle = HitAngle(here.X - from.X, here.Y - from.Y);
        var knockback = !blocked && !damageSuppressed && life > 0
            ? MercenaryHitKnockbackLocked(player, m, a, here, from, stats, now) : null;
        var direction = a.KnockbackDirection;
        bool mercenaryLeapSlam = a.Effect == MonsterSkills.MercenaryLeapSlam;
        if (mercenaryLeapSlam) direction ??= GroundSlamWave.Direction(from, here);
        var pushStats = !blocked && life > 0 && !player.Immune && a.Effect is int pushEffect
            && ((m.Variety?.Row, pushEffect) is (8681, 534 or 540 or 11666) or (8720, 7224) || mercenaryLeapSlam
                || pushEffect == ArcaneNovaEffect)
            ? NativeMonsterSkillStats(SkillsFor(player), pushEffect, m.Level) : null;
        bool guaranteedPush = NativeMonsterStat(pushStats, Stat.GlobalKnockback) != 0
            || NativeMonsterStat(pushStats, Stat.LeapSlamAlwaysKnockbackWithinRange) != 0;
        if (!blocked && life > 0 && (direction is not null && pushStats is not null || guaranteedPush)
            && m.Effects[Stat.CannotKnockback] == 0 && NativeMonsterStat(pushStats, Stat.CannotKnockback) == 0
            && StatOf(Stat.CannotBeKnockedBack) <= 0 && !ActiveSkillCannotBeKnockedBack(player, now)
            && !GameServer.Core.World.RandomRolls.Chance(StatOf(Stat.AvoidKnockbackPct), 100, player.IncomingHitRandom))
        {
            var pushFrom = direction is { } vector
                ? (here.X - (int)Math.Round(vector.Item1 * 100), here.Y - (int)Math.Round(vector.Item2 * 100))
                : m.Walk.Position(now);
            int attackerSize = Math.Max(0, LivingCollision.Size(m)), targetSize = LivingCollision.PlayerSize;
            double distanceFactor = Math.Max(0, 1 + NativeMonsterStat(pushStats, Stat.KnockbackDistancePlusPct) / 100d);
            double cells = distanceFactor * KnockbackMinimumMetres * CellsPerMetre * (attackerSize + 5d) / (targetSize + 5d);
            if (KnockbackDestination(pushFrom, here, cells, (x, y) =>
                player.Layout.WalkableFor(x, y, targetSize) && !player.Barrier.Contains((x, y))) is { } pushTo)
            {
                BumpPlayerAction(player);
                SetChannelSkill(player, 0, now);
                player.Walk.Teleport(pushTo.X, pushTo.Y, now);
                int speed = NativeMonsterStat(pushStats, Stat.BaseKnockbackSpeedPlusPct);
                knockback = NativeKnockbackFor(here, pushTo, targetSize, attackerSize: attackerSize)
                    with { SpeedMod = (short)Math.Clamp(speed, short.MinValue, short.MaxValue) };
            }
        }
        ApplyNativeKnockback(knockback, ref hitFlags, ref hitKind, ref hitAngle, out ushort pushSpeed, out ushort pushDistance);
        var packet = InstanceProtocol.ActionHit(id, sequence, player.Id, flags: hitFlags, kind: hitKind,
            code: HitCode(mitigated), angle: hitAngle, u3c: pushSpeed, u3e: pushDistance);
        if (!blocked && meleeHit)
            EnemyFortifyOnHitLocked(player, id, m, a, rolled, player.PlayerMaxLife, MonsterRarity.Normal, now);
        ApplyPunishmentOnHitLocked(player, m, now);
        var hitDebuffs = !blocked && life > 0 ? CollectMonsterHitDebuffs(player, a, m.Effects, player.IncomingHitRandom, stats, conditionalMaim, now) : null;
        if (!blocked && !damageSuppressed && life > 0 && a.Effect == MercenaryReapEffect
            && MercenaryBloodSpellDebuff(player, m, MercenaryReapEffect) is { } reap)
            hitDebuffs = hitDebuffs is null ? [reap] : [.. hitDebuffs, reap];
        // Defender-side when-hit penalties still trigger on a block. Use normal debuff admission for immunities.
        if (life > 0)
        {
            bool silence = GameServer.Core.World.RandomRolls.Chance(StatOf(Stat.CursedWithSilenceWhenHitPctChance), 100, player.IncomingHitRandom);
            bool hinder = spellHit && GameServer.Core.World.RandomRolls.Chance(StatOf(Stat.ChanceToBeHinderedWhenHitBySpellsPct), 100, player.IncomingHitRandom);
            if (silence || hinder)
            {
                List<MonsterDebuffSpec> combined = hitDebuffs is null ? [] : [.. hitDebuffs];
                if (silence && !combined.Exists(x => x.Row == SilencePlayerBuffRow))
                    combined.Add(new(SilencePlayerBuffRow, SilencePlayerDebuffStats, 3));
                if (hinder && !combined.Exists(x => x.Row == HinderedBuffRow))
                    combined.Add(new(HinderedBuffRow, HinderAuraPlayerStats, HinderSeconds));
                hitDebuffs = combined;
            }
        }
        if (!blocked && !damageSuppressed && life > 0 && a.Effect == MercenaryConvictionWave)
        {
            var own = GolemData.Skill(SkillsFor(player), MercenaryConvictionWave, m.Level).Stats;
            int magnitude = own.GetValueOrDefault(Stat.PurgeExposeResistPctMatchingHighestElementDamage);
            var strongest = ExposureTypes.MaxBy(type => ailmentTaken[type].Min);
            if (magnitude < 0 && ailmentTaken[strongest].Min > 0)
            {
                int index = Array.IndexOf(ExposureTypes, strongest);
                uint resistance = strongest switch
                {
                    DamageType.Fire => Stat.BaseFireDamageResistancePct,
                    DamageType.Cold => Stat.BaseColdDamageResistancePct,
                    _ => Stat.BaseLightningDamageResistancePct,
                };
                double exposureSeconds = SkillDurationModifiers.Seconds(
                    own.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration),
                    key => m.Effects[key], own.GetValueOrDefault, SkillDurationModifiers.Kinds.Secondary);
                MonsterDebuffSpec exposure = new(ExposureBuffRows[index], new Dictionary<uint, int> { [resistance] = magnitude },
                    exposureSeconds);
                hitDebuffs = hitDebuffs is null ? [exposure] : [.. hitDebuffs, exposure];
            }
        }
        if (!blocked && !damageSuppressed && life > 0
            && a.Effect == MercenaryExsanguinateEffect
            && MercenaryBloodSpellDebuff(player, m, MercenaryExsanguinateEffect) is { } blood)
            hitDebuffs = hitDebuffs is null ? [blood] : [.. hitDebuffs, blood];
        if (!blocked && !damageSuppressed && life > 0 && a.Effect == MercenaryAshenFissure
            && GameServer.Core.World.RandomRolls.Chance(NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player), MercenaryAshenFissure, m.Level),
                Stat.CoverInAshOnHitPct), 100, player.IncomingHitRandom))
            hitDebuffs = hitDebuffs is null ? [MonsterHitCoveredInAsh] : [.. hitDebuffs, MonsterHitCoveredInAsh];
        if (!blocked && !damageSuppressed && life > 0
            && GameServer.Core.World.RandomRolls.Chance(a.UnnerveOnHitPct, 100, player.IncomingHitRandom))
            hitDebuffs = hitDebuffs is null ? [MonsterHitUnnerve] : [.. hitDebuffs, MonsterHitUnnerve];
        if (!blocked && !damageSuppressed && life > 0)
        {
            long ashChance = m.Effects[Stat.CoverInAshOnHitPct];
            if (GameServer.Core.World.RandomRolls.Chance((int)Math.Clamp(ashChance, 0, 100), 100, player.IncomingHitRandom))
                hitDebuffs = hitDebuffs is null ? [MonsterHitCoveredInAsh] : [.. hitDebuffs, MonsterHitCoveredInAsh];
        }
        if (!blocked && life > 0)
            TryQueueRandomMarkOnHitLocked(player, id, m, now, player.IncomingHitRandom);
        if (meleeHit && checkRange && !blocked && IsSandwornFrostBlades(m.Variety, a.Effect))
            QueueSandwornFrostBlades(player, player.Id, id, m, a, from, here, sequence);
        if (meleeHit && checkRange && !blocked && IsOrdinaryMoltenStrike(m.Variety, a.Effect))
            QueueOrdinaryMoltenStrike(player, id, m, a, from, here, sequence);
        return new(packet, life, player.PlayerMana, manaBefore, damage, rawDamage, blocked, monsterCritical, recovery, armour, spirit)
        {
            Debuffs = hitDebuffs is { Count: > 0 } ? (id, hitDebuffs) : null,
            Siphon = !damageSuppressed && hitDebuffs is { Count: > 0 } && a.Effect == MercenaryEssenceDrainEffect
                ? new(m, now, NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player), MercenaryEssenceDrainEffect, m.Level),
                    Stat.SiphonLifeLeechFromDamagePermyriad)) : null,
            AttackHitSpells = !blocked && attackHit && RollAttackHitSpellsLocked(player, m, now) is { } spells ? (m, spells, here) : null,
            SurgeGround = !blocked && surgeIgnite > 0 ? CaptureMercenarySurgeGround(player, m, here, now, surgeIgnite) : null,
            StunSeconds = stunningHit ? recovery?.Seconds ?? 0 : 0,
        };
    }

    static PlayerRecoveryIntent? CommitIncomingPlayerHitRecoveryLocked(Player player, int stunDamage, double now,
        uint attacker, PlayerHitRecovery.HitContext hit, IReadOnlyDictionary<uint, int> stats, double stunDurationIncrease,
        out bool stunningHit)
    {
        stunningHit = false;
        if ((stunDamage <= 0 && !hit.AlwaysStun) || RetaliationPreventsStun(player, now) || KiaraImmunityAt(player, now)) return null;
        int Get(uint key) => HitRecoveryStat(stats, key);
        void Trace(string reason)
        {
            if (Get(WardBreakEffects.StunRecoverySource) > 0)
                Console.WriteLine($"[gateway] Turtle Shell stun: {reason}");
        }
        int skillAvoidance = ActiveSkillStunAvoidance(player, now);
        if (skillAvoidance == 100)
        { Trace("active skill stun immunity"); return null; }
        // A freeze already holds the player, and its action factor would stretch the recovery a hundredfold.
        if (player.ElementalAilments.ActionFactor(now) == 0) { Trace("frozen"); return null; }
        // Soul of the Brine King: cannot be stunned if stunned or blocked a stunning hit in the past 2 seconds.
        if (Get(Stat.CannotBeStunnedIfHaveBeenStunnedOrBlockedStunningHitInPast2Seconds) != 0
            && now - player.LastStunnedOrBlockedStunAt < 2.0)
        { Trace("brine king stun immunity"); return null; }
        if (Get(Stat.CannotBeStunnedWith25Rage) != 0
            && player.Rage.Read(ProjectileWorldTime(player), RageStats.Inputs(player, Get)).Effective >= 25) return null;
        if (HasOccultistEnergyShieldStunImmunity(stats, hit.HasCurrentEnergyShield)) return null;
        double chance = PlayerHitRecovery.Chance(stunDamage, player.Pools.LifeBasedHitThreshold, Get, hit,
            applyEnergyShieldAvoidance: false);
        if (skillAvoidance > 0) chance *= (100 - skillAvoidance) / 100d;
        int ignoreWhileCasting = ChannelInterruptionAvoidance(player, Get(Stat.AvoidInterruptionWhileCastingPct));
        if (chance > 0 && ignoreWhileCasting > 0 && InSpellCast(player, now))
            chance *= (100 - Math.Min(ignoreWhileCasting, 100)) / 100d;
        float seconds = hit.Blocked
            ? PlayerHitRecovery.BlockDuration(Get, PlayerActionFactor(player))
            : PlayerHitRecovery.Duration(Get, PlayerActionFactor(player), melee: hit.Melee,
                stunDurationIncrease: stunDurationIncrease);
        double roll = seconds > 0 ? AreaRng(player).NextDouble() * 100 : 100;
        double recoveryChance = hit.HasCurrentEnergyShield ? chance * .5 : chance;
        if (seconds <= 0 || roll >= chance || player.Closed || player.PlayerLife == 0)
        { Trace($"not accepted (chance {chance:0.###}%, duration {seconds:0.###} s)"); return null; }
        if (roll >= recoveryChance)
        {
            stunningHit = !hit.Blocked;
            return null;
        }
        // Warlord's Mark on the player: a chance to double the stun (a block's recovery is not a stun).
        if (!hit.Blocked && Get(Stat.EnemyChanceToDoubleStunDurationPctVsSelf) is > 0 and var doubled
            && GameServer.Core.World.RandomRolls.Chance(doubled, 100, AreaRng(player)))
            seconds *= 2;
        if (!player.HitRecovery.Begin(now, seconds))
        {
            if (hit.Blocked)
            {
                player.LastStunnedOrBlockedStunAt = now;
                player.RecentEvents.Record(StatConditions.BlockedStun, now);
                RecordIncomingHitTriggers(player, 0, now, stunned: true, attacker: attacker);
            }
            Trace("not accepted (already recovering)");
            return null;
        }
        stunningHit = !hit.Blocked;
        Trace($"accepted ({(hit.Blocked ? "block recovery, " : "")}{seconds:0.###} s)");
        player.LastStunnedOrBlockedStunAt = now;
        bool stunnedNearby = false;
        if (hit.Blocked)
        {
            player.RecentEvents.Record(StatConditions.BlockedStun, now);
        }
        else
        {
            player.RecentEvents.Record(StatConditions.BeenStunned, now);
            WardBreakOnStunLocked(player, now, Get);
            if (Get(Stat.GainAdrenalineForXMsPer100MsStunDurationOnYou) is > 0 and var adrenalinePer100)
                AdrenalineOnStunnedLocked(player, now, seconds, adrenalinePer100);
            RecordUniqueTriggerStunnedLocked(player, stats, now);
            if (Get(Stat.DamageTakenPctRecoveredAsEnergyShieldFromStunningHits) is > 0 and var recoverPct
                && Get(Stat.CannotRecoverEnergyShield) == 0 && Get(Stat.NoEnergyShieldRecovery) == 0)
            {
                player.EnergyShield.Gain((double)stunDamage * recoverPct / 100, EnergyShieldGainCeiling(player, stats));
                TrimLeechLocked(player);
            }
            stunnedNearby = StunNearbyEnemiesWhenStunnedLocked(player, now, Get(Stat.StunNearbyEnemiesWhenStunnedChancePct));
        }
        bool uninterruptible = ActiveSkillCannotBeInterrupted(player, now);
        int action = uninterruptible ? player.ActionCount : BumpPlayerAction(player);
        bool wasCharging = IsShieldChargeActive(player);
        if (!uninterruptible)
        {
            CancelMeleeRepeats(player, now);
            ClearLeapRecovery(player);
            EndShieldChargeIfInterrupted(player);
            SetChannelSkill(player, 0, now); player.NextAttackAt = now;
            // A lockstep client's held channel starts again after the recovery: the server repeats a held key.
            if (player.Connection.LockstepClient) player.LockstepSkill.Interrupt();
            player.LockstepActionBackswingUntil = 0;
            player.LockstepActionBackswingSnapped = false;
            player.LockstepActionScheduledAt = 0;
            if (!player.Connection.LockstepClient)
            {
                if (wasCharging) player.Walk.Cancel(now);
                else player.Walk.Pause(now, seconds);
            }
        }
        // Retail PoE 3.29: Cast when Stunned Support triggers "when Stunned or when you Block a Stunning Hit".
        RecordIncomingHitTriggers(player, 0, now, stunned: true, attacker: attacker);
        return new(player.ProjectileEpoch, action, player.HitRecovery.Until, seconds, stunnedNearby);
    }

    // What a monster's hit can inflict on the player, from the state they were in before it.
    static PlayerElementalAilments.HitSettings IncomingHitAilments(Player player, SpawnedMonster m, MonsterAttack a,
        uint lifeBefore, IReadOnlyDictionary<uint, int> stats, double now)
    {
        var ailments = MergeMonsterModAilments(a.Ailments, m);
        if (!a.Spell && !a.Secondary)
            ailments = ailments with
            {
                Attack = true,
                IgniteChance = ActorScale.Saturate((long)ailments.IgniteChance + ailments.SourceStat(Stat.AttackIgniteChancePct)),
            };
        else if (a.Spell && !a.Secondary)
            ailments = ailments with { Spell = true };
        if (ailments.SourceStat(Stat.AlwaysShockLowLifeEnemies) != 0
            && CriticalOnLowLife(lifeBefore, player.PlayerMaxLife, stats))
            return ailments with { ShockChance = 100 };
        if (a.Spell && !a.Secondary && ailments.SourceStat(Stat.SpellChanceToShockFrozenEnemiesPct) is int frozenShockChance and not 0
            && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Freeze, now) > 0)
            return ailments with { ShockChance = ActorScale.Saturate((long)ailments.ShockChance + frozenShockChance) };
        return ailments;
    }

    static PlayerElementalAilments.HitSettings MergeMonsterModAilments(PlayerElementalAilments.HitSettings skill, SpawnedMonster m) =>
        MergeMonsterModAilments(skill, m.Effects, m.Hostile,
            HasAppliedSource(m.Mods.AppliedSources, MonsterModEffects.HostileAilmentPenaltiesSource));

    static PlayerElementalAilments.HitSettings MergeMonsterModAilments(PlayerElementalAilments.HitSettings skill, MonsterModEffects e) =>
        MergeMonsterModAilments(skill, e, hostile: true, hasInnatePenalties: e.Ids.ContainsKey(Stat.MonsterIgniteDamagePlusPctFinal));

    static PlayerElementalAilments.HitSettings MergeMonsterModAilments(PlayerElementalAilments.HitSettings skill, MonsterModEffects e,
        bool hostile, bool hasInnatePenalties)
    {
        bool guaranteed = e[Stat.AlwaysCauseElementalStatusAilment] != 0
            || (skill.SourceStats?.Invoke(Stat.AlwaysCauseElementalStatusAilment) ?? 0) != 0;
        int combined = e[Stat.ChanceToFreezeShockIgnitePct];
        int MergeChance(int skillChance, uint always, uint basis, uint chance) =>
            guaranteed || e[always] != 0 || (skill.SourceStats?.Invoke(always) ?? 0) != 0 ? 100
                : (int)Math.Clamp((long)skillChance + e[basis] + e[chance] + combined, int.MinValue, 100);
        int ignite = MergeChance(skill.IgniteChance, Stat.AlwaysIgnite, Stat.BaseChanceToIgnitePct, Stat.ChanceToIgnitePct);
        int freeze = MergeChance(skill.FreezeChance, Stat.AlwaysFreeze, Stat.BaseChanceToFreezePct, Stat.ChanceToFreezePct);
        int shock = MergeChance(skill.ShockChance, Stat.AlwaysShock, Stat.BaseChanceToShockPct, Stat.ChanceToShockPct);
        bool all = e[Stat.AllDamageCanIgniteFreezeShock] != 0;
        bool prohibit = e[Stat.CannotInflictStatusAilments] != 0 || e[Stat.NeverIgniteChillFreezeShock] != 0;
        bool prohibitCold = prohibit || e[Stat.NeverFreezeOrChill] != 0;
        int monsterIgniteFinal = ActorScale.Saturate((long)(skill.MonsterIgniteDamageFinalPct ?? 0)
            + e[Stat.MonsterIgniteDamagePlusPctFinal]
            + (hostile && !hasInnatePenalties ? MonsterModEffects.InnateIgniteDamageFinalPct : 0));
        return skill with
        {
            SourceEffects = e,
            NeverIgnite = skill.NeverIgnite || prohibit || e[Stat.NeverIgnite] != 0,
            NeverChill = skill.NeverChill || prohibitCold || e[Stat.NeverChill] != 0,
            NeverFreeze = skill.NeverFreeze || prohibitCold || e[Stat.NeverFreeze] != 0,
            NeverShock = skill.NeverShock || prohibit || e[Stat.NeverShock] != 0,
            IgniteChance = ignite,
            FreezeChance = freeze,
            ShockChance = shock,
            AllDamageCanChill = skill.AllDamageCanChill || e[Stat.AllDamageCanChill] != 0,
            PhysicalDamageCanChill = skill.PhysicalDamageCanChill || e[Stat.PhysicalDamageCanChill] != 0,
            AllDamageCanIgnite = skill.AllDamageCanIgnite || all || e[Stat.AllDamageCanIgnite] != 0,
            AllDamageCanFreeze = skill.AllDamageCanFreeze || all || e[Stat.AllDamageCanFreeze] != 0,
            AllDamageCanShock = skill.AllDamageCanShock || all || e[Stat.AllDamageCanShock] != 0,
            IgniteDamageIncreasedPct = ActorScale.Saturate((long)skill.IgniteDamageIncreasedPct + e[Stat.IgniteDamagePlusPct] + e[Stat.BurnDamagePlusPct]),
            MonsterIgniteDamageFinalPct = monsterIgniteFinal,
            IgniteDurationPlusPct = ActorScale.Saturate((long)skill.IgniteDurationPlusPct + e[Stat.IgniteDurationPlusPct]),
            FreezeDurationPlusPct = ActorScale.Saturate((long)skill.FreezeDurationPlusPct + e[Stat.FreezeDurationPlusPct]),
            ChillEffectPlusPct = ActorScale.Saturate((long)skill.ChillEffectPlusPct + e[Stat.ChillEffectPlusPct]),
            ChillDurationPlusPct = ActorScale.Saturate((long)skill.ChillDurationPlusPct + e[Stat.ChillDurationPlusPct]),
            ShockDurationPlusPct = ActorScale.Saturate((long)skill.ShockDurationPlusPct + e[Stat.ShockDurationPlusPct]),
            ShockEffectPlusPct = ActorScale.Saturate((long)skill.ShockEffectPlusPct + e[Stat.ShockEffectPlusPct]),
        };
    }

    static int MonsterAttackCriticalBase(Player player, SpawnedMonster source, MonsterAttack attack, double now)
    {
        if (attack.Secondary) return 0;
        int chance = !attack.Spell ? attack.WeaponBaseCriticalChance ?? MonsterBaseCritChancePermyriad
            : (attack.Effect is int effect ? SkillsFor(player).SpellCritChance(effect, source.Level) ?? 0 : 0)
                + MercenaryFrostShieldSpellCritPermyriad(source, AreaTime(player));
        int warcry = MonsterSkills.ActiveSkillBuff(source, MercenaryBattlemagesCry, now)
            ?.GetValueOrDefault(Stat.AdditionalBaseCriticalStrikeChance) ?? 0;
        return ActorScale.Saturate((long)chance + warcry);
    }

    static readonly IReadOnlyDictionary<uint, int> PlayerCrushedDebuffStats =
        new Dictionary<uint, int> { [Stat.BaseAdditionalPhysicalDamageReductionPct] = -CrushReductionPct };

    // shortcut: use 20% less speed for four seconds until native magnitude and duration can be measured.
    static readonly MonsterDebuffSpec SuppressingFireOnHit = new(231, new Dictionary<uint, int>
    {
        [Stat.SuppressingFireDebuffCastSpeedPlusPctFinal] = -20,
        [Stat.SuppressingFireDebuffNonMeleeAttackSpeedPlusPctFinal] = -20,
    }, 4);

    // ReminderTextCurseVulnerability gives the base hex applied by the monster's chance stat.
    static readonly MonsterDebuffSpec MonsterVulnerabilityOnHit = new(CurseCatalog.All["Vulnerability"].Buff,
        new Dictionary<uint, int>
        {
            [Stat.PhysicalDamageTakenPlusPct] = 15,
            [Stat.ReceiveBleedingChancePctWhenHitByAttack] = 25,
            [Stat.CursedByVulnerability] = 1,
            [Stat.YouAreCursedWithVulnerability] = 1,
        }, 8);

    // shortcut: use the shared on-hit debuff duration until the altar-specific Frost duration is verified.
    static readonly MonsterDebuffSpec MonsterHitUnnerve = new(UnnervedBuffRow,
        new Dictionary<uint, int> { [Stat.IsUnnerved] = 1 }, HitDebuffSeconds);

    static readonly MonsterDebuffSpec MonsterHitCoveredInFrost = new(CoveredInFrostBuffRow, new Dictionary<uint, int>
    {
        [Stat.CoveredInFrostCriticalStrikeChancePlusPctFinal] = CoveredInFrostCriticalPct,
        [Stat.ColdDamageTakenPlusPct] = CoveredInFrostColdTakenPct,
    }, HitDebuffSeconds);
    internal const int MercenaryAshenFissure = 5924;
    static readonly MonsterDebuffSpec MonsterHitCoveredInAsh = new(CoveredInAshBuffRow, new Dictionary<uint, int>
    {
        [Stat.CoveredInAshMovementSpeedPlusPctFinal] = -20,
        [Stat.FireDamageTakenPlusPct] = CoveredInAshFireTakenPct,
    }, HitDebuffSeconds);

    static readonly IReadOnlyDictionary<uint, int> MonsterHitMaimStats = new Dictionary<uint, int> { [Stat.MovementVelocityPlusPct] = -30 };

    const ushort PetrifiedPlayerBuffRow = 613; // BuffDefinitions[613] = petrified
    static readonly IReadOnlyDictionary<uint, int> MonsterHitPetrifiedStats = new Dictionary<uint, int>
    {
        [Stat.IsPetrified] = 1,
        [Stat.ActionSpeedMinusPct] = 100,
    };

    static readonly (string Effect, uint Flag, ushort Buff)[] MonsterHitRandomHexes =
    [
        ("TemporalChains", Stat.YouAreCursedWithTemporalChains, 69),
        ("ElementalWeakness", Stat.YouAreCursedWithElementalWeakness, 70),
        ("Flammability", Stat.YouAreCursedWithFlammability, 71),
        ("Frostbite", Stat.YouAreCursedWithFrostbite, 72),
        ("Conductivity", Stat.YouAreCursedWithConductivity, 73),
        ("Enfeeble", Stat.YouAreCursedWithEnfeeble, 76),
        ("Vulnerability", Stat.YouAreCursedWithVulnerability, 79),
        ("Punishment", Stat.YouAreCursedWithPunishment, 81),
        ("Despair", Stat.YouAreCursedWithDespair, 1016),
    ];

    static int ConditionalMonsterMaimChance(Player player, MonsterAttack attack, MonsterModEffects effects, double now)
    {
        if (attack.Spell) return 0;
        int bleeding = effects[Stat.MaimBleedingEnemiesOnHitPct];
        int blood = effects[Stat.MaimOnHitPctWithAtLeast3StacksOfCorruptedBlood];
        return ActorScale.Saturate((bleeding != 0 && player.IncomingAilments.Bleeding(now) ? (long)bleeding : 0)
            + (blood != 0 && CorruptedBloodStacks(player, now) >= 3 ? blood : 0));
    }

    static IReadOnlyList<MonsterDebuffSpec>? CollectMonsterHitDebuffs(Player player, MonsterAttack attack, MonsterModEffects e, Random random,
        IReadOnlyDictionary<uint, int> playerStats, int conditionalMaim, double now)
    {
        var baseDebuffs = attack.Debuffs;
        var hitDebuffs = attack.HitDebuffs;
        bool intimidate = !attack.Secondary && !attack.Spell
            && GameServer.Core.World.RandomRolls.Chance(attack.IntimidateOnHitPct, 100, random);
        bool crush = e[Stat.ChanceToCrushOnHitPct] is int cc and > 0
            && GameServer.Core.World.RandomRolls.Chance(cc, 100, random);
        bool suppressingFire = GameServer.Core.World.RandomRolls.Chance(e[Stat.ChanceToApplySuppressionOnHitPct], 100, random);
        int fireExp = e[Stat.FireExposureOnHitMagnitude];
        int coldExp = e[Stat.ColdExposureOnHitMagnitude];
        int lightExp = e[Stat.LightningExposureOnHitMagnitude];
        if (GameServer.Core.World.RandomRolls.Chance(
            ActorScale.Saturate((long)e[Stat.BaseInflictFireExposureOnHitPctChance] + attack.FireExposureChance), 100, random))
            fireExp = Math.Min(fireExp, -10);
        if (GameServer.Core.World.RandomRolls.Chance(e[Stat.BaseInflictColdExposureOnHitPctChance], 100, random)) coldExp = Math.Min(coldExp, -10);
        if (GameServer.Core.World.RandomRolls.Chance(e[Stat.BaseInflictLightningExposureOnHitPctChance], 100, random)) lightExp = Math.Min(lightExp, -10);
        double wither = e[Stat.WitheredOnHitFor2SecondsPctChance] == 0 && e[Stat.WitheredOnHitChancePct] == 0
            ? 0 : WitherRoll(key => e[key], random);
        if (e[Stat.InflictAllExposureOnHit] != 0)
        {
            fireExp = Math.Min(fireExp, DefaultExposure);
            coldExp = Math.Min(coldExp, DefaultExposure);
            lightExp = Math.Min(lightExp, DefaultExposure);
        }
        // Maim on hit (attacks) and Hinder on hit (spells), from any source of those monster stats (map mods, Oshabi's vine, Betrayal upgrades): four seconds each.
        int maimChance = ActorScale.Saturate((long)attack.MaimChance + (attack.Spell ? 0 : e[Stat.MaimOnHitPct]) + conditionalMaim);
        bool maim = GameServer.Core.World.RandomRolls.Chance(maimChance, 100, random);
        bool hinder = attack.Spell && GameServer.Core.World.RandomRolls.Chance(e[Stat.SpellsChanceToHinderOnHitPct], 100, random);
        bool temporalChains = GameServer.Core.World.RandomRolls.Chance(e[Stat.CurseOnHitPctTemporalChains], 100, random)
            || playerStats.GetValueOrDefault(Stat.EnemiesThatHitYouInflictTemporalChains) != 0;
        int vulnerabilityChance = ActorScale.Saturate((long)e[Stat.CurseOnHitPctVulnerability] + attack.VulnerabilityOnHitPct);
        bool vulnerability = GameServer.Core.World.RandomRolls.Chance(vulnerabilityChance, 100, random);
        // A species' own curse_on_hit_level_* mod: every hit that lands applies that hex at the mod's level.
        int vulnerabilityLevel = e[Stat.CurseOnHitLevelVulnerability];
        int enfeebleLevel = e[Stat.CurseOnHitLevelEnfeeble];
        int randomCurses = Math.Max(0, e[Stat.ApplyXRandomCursesOnHit]);
        int uncursedChance = e[Stat.RandomCurseOnHitPctAgainstUncursedEnemies];
        if (randomCurses == 0 && uncursedChance > 0 && !HasAnyPlayerCurse(player, now)
            && !playerStats.Any(stat => stat.Value != 0 && IsCurseFlagStat(stat.Key))
            && GameServer.Core.World.RandomRolls.Chance(uncursedChance, 100, random))
            randomCurses = 1;
        int petrifySeconds = playerStats.GetValueOrDefault(Stat.ImmuneToPetrification) != 0
            ? 0 : Math.Max(0, e[Stat.ApplyPetrificationForXSecondsOnHit]);
        // A Deserter's Touch or Grip (5% / 25%): Debilitate for one second.
        bool debilitate = GameServer.Core.World.RandomRolls.Chance(e[Stat.DebilitateEnemiesFor1SecondOnHitPctChance], 100, random);
        bool coveredInFrost = e[Stat.CoverInFrostOnHit] > 0
            || e[Stat.CoverInFrostOnHitPct] > 0
                && GameServer.Core.World.RandomRolls.Chance(e[Stat.CoverInFrostOnHitPct], 100, random);
        if (!intimidate && !coveredInFrost && !crush && !suppressingFire && wither <= 0 && !maim && !hinder && !vulnerability && !temporalChains
            && vulnerabilityLevel <= 0 && enfeebleLevel <= 0
            && randomCurses == 0 && petrifySeconds == 0 && fireExp >= 0 && coldExp >= 0 && lightExp >= 0 && !debilitate)
        {
            if (hitDebuffs.Count == 0) return baseDebuffs.Count > 0 ? baseDebuffs : null;
            if (baseDebuffs.Count == 0) return hitDebuffs;
        }
        List<MonsterDebuffSpec> list = [.. baseDebuffs, .. hitDebuffs];
        if (coveredInFrost) list.Add(MonsterHitCoveredInFrost);
        if (intimidate) list.Add(new(IntimidatedBuffRow, new Dictionary<uint, int> { [Stat.IsIntimidated] = 1 }, HitDebuffSeconds));
        if (vulnerability && vulnerabilityLevel <= 0) list.Add(MonsterVulnerabilityOnHit);
        if (crush) list.Add(new(CrushedBuffRow, PlayerCrushedDebuffStats, CrushSeconds));
        if (suppressingFire) list.Add(SuppressingFireOnHit);
        if (wither > 0) list.Add(new(WitheredBuffRow, new Dictionary<uint, int>
        {
            [Stat.ChaosDamageTakenPlusPct] = (int)Math.Round(WitheredStackTaken(e[Stat.WitheredEffectPlusPct])),
        }, wither));
        if (maim) list.Add(new(MaimedBuffRow, MonsterHitMaimStats, MaimSeconds));
        if (hinder) list.Add(new(HinderedBuffRow, HinderAuraPlayerStats, HinderSeconds));
        if (temporalChains && !list.Exists(x => x.Row == CurseCatalog.All["TemporalChains"].Buff))
        {
            var curse = ItemCurseStats(SkillsFor(player), "TemporalChains", 1);
            if (curse.GetValueOrDefault(Stat.BaseSkillEffectDuration) is > 0 and var duration)
                list.Add(new(CurseCatalog.All["TemporalChains"].Buff, MonsterSkills.CursePlayerStats(curse), duration / 1000d));
        }
        if (randomCurses > 0)
        {
            int count = Math.Min(randomCurses, MonsterHitRandomHexes.Length);
            Span<int> order = stackalloc int[MonsterHitRandomHexes.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            var skills = SkillsFor(player);
            for (int i = 0; i < count; i++)
            {
                int pick = random.Next(i, order.Length);
                (order[i], order[pick]) = (order[pick], order[i]);
                var hex = MonsterHitRandomHexes[order[i]];
                if (hex.Effect == "Vulnerability" && vulnerabilityLevel > 0
                    || hex.Effect == "Enfeeble" && enfeebleLevel > 0) continue;
                // The skill's own hex of this row (the screech's level 15) stays: a later level 1 entry
                // would replace it.
                int own = list.FindIndex(x => x.Row == hex.Buff);
                if (own >= 0 && own < baseDebuffs.Count + hitDebuffs.Count) continue;
                var native = ItemCurseStats(skills, hex.Effect, 1);
                var curseStats = MonsterSkills.CursePlayerStats(native);
                curseStats[hex.Flag] = 1;
                double duration = native.GetValueOrDefault(Stat.BaseSkillEffectDuration) is > 0 and var ms ? ms / 1000d : 8d;
                list.Add(new(hex.Buff, curseStats, duration));
            }
        }
        if (vulnerabilityLevel > 0) AddMonsterLevelHex(list, SkillsFor(player), "Vulnerability", vulnerabilityLevel);
        if (enfeebleLevel > 0) AddMonsterLevelHex(list, SkillsFor(player), "Enfeeble", enfeebleLevel);
        if (petrifySeconds > 0)
            list.Add(new(PetrifiedPlayerBuffRow, MonsterHitPetrifiedStats, petrifySeconds));
        if (debilitate) list.Add(new(DebilitateBuffRow, DebilitateStats, 1));
        if (fireExp < 0) list.Add(new(ExposureBuffRows[0], new Dictionary<uint, int> { [Stat.BaseFireDamageResistancePct] = fireExp }, ExposureSeconds));
        if (coldExp < 0) list.Add(new(ExposureBuffRows[1], new Dictionary<uint, int> { [Stat.BaseColdDamageResistancePct] = coldExp }, ExposureSeconds));
        if (lightExp < 0) list.Add(new(ExposureBuffRows[2], new Dictionary<uint, int> { [Stat.BaseLightningDamageResistancePct] = lightExp }, ExposureSeconds));
        return list;
    }

    internal static void AddMonsterLevelHex(List<MonsterDebuffSpec> list, SkillCatalog catalog, string effect,
        int level)
    {
        var native = ItemCurseStats(catalog, effect, level);
        if (native.GetValueOrDefault(Stat.BaseSkillEffectDuration) is not (> 0 and var duration)) return;
        var hex = Array.Find(MonsterHitRandomHexes, h => h.Effect == effect);
        var stats = MonsterSkills.CursePlayerStats(native);
        stats[hex.Flag] = 1;
        if (effect == "Vulnerability") stats[Stat.CursedByVulnerability] = 1;
        list.Add(new(hex.Buff, stats, duration / 1000d));
    }

    // The packets after a committed hit: energy shield, native recovery, the life bar and life, mana, death or flask charges.
    public static async Task PresentMonsterHit(Player player, uint id,
        MonsterHitOutcome hit)
    {
        if (!CurrentGameWork) return;
        await SendPlayerEnergyShield(player);
        if (!CurrentGameWork) return;
        if (hit.Spirit) await SendSpiritChieftain(player);
        if (!CurrentGameWork) return;
        if (hit.Recovery is not null) await SendPlayerHitRecovery(player, hit.Recovery);
        if (!CurrentGameWork) return;
        // At 0 the Life tick stops refreshing the overhead life bar (see Attack): hide it.
        if (hit.Life == 0)
            { SetStats(player, player.Id, [(Stat.HideMiniLifeBar, 1)]); Note("0x01b3 player hide_mini_life_bar = 1"); }
        if (ServerTrace.Combat || hit.Life == 0)
            Note($"0x01b1 player hit by monster 0x{id:x} for {hit.Damage}{(hit.Critical ? " (critical)" : "")}" +
                $"{(hit.RawDamage != hit.Damage ? $" ({hit.RawDamage} physical before {DamageModel.ArmourReduction(hit.Armour.EffectiveArmour, hit.RawDamage)}% armour, effective rating {hit.Armour.EffectiveArmour})" : "")}" +
                $"{(hit.Blocked ? " (blocked)" : "")}, life {hit.Life}/{player.PlayerMaxLife}{(hit.Life == 0 ? " (dies)" : "")}");
        if (hit.Mana != hit.ManaBefore)
            await SendPlayerMana(player,
                $"0x01b1 player mana {hit.Mana} ({(long)hit.Mana - hit.ManaBefore:+0;-0}{(hit.Blocked ? ", blocked" : "")})");
        if (!CurrentGameWork) return;
        if (hit.Life > 0)
        {
            if (player.PlayerLife > 0 && IncomingHitTriggersPending(player))
                ReleaseDamageTakenTriggers(player, ProjectilesFor(player));
            if (!hit.Blocked) await SendAttackerSlows(player, id);
            await GainFlaskChargesWhenHit(player, hit.Critical);
            if (hit.Debuffs is { } debuffs)
                foreach (var spec in debuffs.Specs)
                    if (spec.Row == EssenceDrainBuffRow && hit.Siphon is not null && BuffRows.Of(spec.Row) is not null)
                        await ApplyPlayerDebuff(player, spec.Row, debuffs.Caster, spec.Stats, spec.Seconds, holder: null, siphon: hit.Siphon);
                    else await ApplyMonsterDebuff(player, debuffs.Caster, spec);
        }

        if (hit.SurgeGround is { } ground && GroundKindOf("Fire") is { } fire)
            await PlaceHostileGround(player, id, fire,
                new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = ground.DamagePerMinute },
                ground.At, ground.Radius, ground.Seconds, combatParticipants: ground.Participants, expectedArea: ground.Area);

        if (hit.AttackHitSpells is { Caster: { Variety: { } variety } caster } cast)
            await CastAttackHitSpells(player, id, caster, variety, cast.Effects, cast.At);

        if (hit.Life == 0)
        {
            await PlayerDied(player, $"0x0055 death screen ({player.Character.League ?? "?"} league)");
            await CampaignBossHelpers.OnPlayerDiedInBossArea(player);
        }
    }

    public const uint AttackerSlow = Stat.EnemiesThatHitYouWithAttackRecentlyAttackSpeedPlusPct;

    static readonly RuleTable<SpawnedMonster, Dictionary<Player, double>> MonsterAttackHits = new();

    static double MonsterAttackHitAt(Player player, SpawnedMonster m)
    {
        if (MonsterAttackHits.TryGetValue(m, out var hits))
            return hits.GetValueOrDefault(player, double.NegativeInfinity);
        return m.HitPlayerAt;
    }

    // A monster's attack time now. Soul of Gruthkul's upgrade: an enemy whose attack hit the player in the last 4 s gets the
    // player's current reduced attack speed (Pools.AttackerSlowPct), additive with its own increases.
    public static double MonsterSwingSeconds(Player player, SpawnedMonster m, double now)
    {
        if (m.Attack is not { } a) return 0;
        var effects = m.Effects;
        int extra = MonsterOnLowLife(m) ? effects[a.Spell ? Stat.CastSpeedPlusPctWhenOnLowLife : Stat.AttackSpeedPlusPctWhenOnLowLife] : 0;
        if (!a.Spell && now - MonsterAttackHitAt(player, m) <= RecentlySeconds) extra += player.Pools.AttackerSlowPct;
        if (a.Spell) extra += m.Ailments.ShockSpeedModifiers(now).Cast;
        double seconds = a.Spell || a.Summon is not null ? a.Seconds : a.Seconds / ProtectorAttackSpeedFactor(player, m, now);
        return MonsterBuffedSkillSeconds(m, a, seconds, extra);
    }

    public static double MonsterBuffedSkillSeconds(SpawnedMonster m, MonsterAttack attack, double seconds,
        int extra = 0)
    {
        var effects = m.Effects;
        var mods = m.Mods.Effects;
        int baseline = attack.Spell ? mods.CastSpeedPct : mods[Stat.AttackSpeedPlusPct] + mods[Stat.AttackAndCastSpeedPlusPct];
        int effective = attack.Spell ? effects.CastSpeedPct : effects[Stat.AttackSpeedPlusPct] + effects[Stat.AttackAndCastSpeedPlusPct];
        int frenzy = MonsterChargesOf(m).Frenzy;
        int bonus = effective - baseline
            + frenzy * attack.FrenzyAttackSpeedPerCharge + extra;
        seconds /= Math.Max(.01, 1 + attack.FrenzyMoreAttackSpeedPerCharge * (double)frenzy / 100);
        return bonus == 0 ? seconds
            : seconds * Math.Max(.1, 1 + baseline / 100d) / Math.Max(.1, 1 + (baseline + bonus) / 100d);
    }

    internal static MonsterAttack MonsterFrenzyAttackDamage(SpawnedMonster monster, MonsterAttack attack)
    {
        if ((attack.FrenzyPhysicalDamagePerCharge == 0 && attack.FrenzyMoreAttackDamagePerCharge == 0)
            || MonsterChargesOf(monster).Frenzy is not (> 0 and var charges))
            return attack;
        double factor = Math.Max(0, 1 + attack.FrenzyMoreAttackDamagePerCharge * (double)charges / 100);
        if (attack.FrenzyPhysicalDamagePerCharge != 0)
        {
            // Vault Hunter's converted and extra damage share the same physical weapon source.
            double baseline = Math.Max(1, 100d + monster.Mods.Effects[Stat.DamagePlusPct] +
                monster.Mods.Effects[Stat.PhysicalDamagePlusPct]
                + monster.Effects[MonsterModEffects.FightDamagePlusPct]);
            factor *= (baseline + charges * attack.FrenzyPhysicalDamagePerCharge) / baseline;
        }
        return attack with { Damage = attack.Damage.Scale(factor) };
    }

    // The attack stats on a monster's Stats component (it carries them from its creation, 11-skills.md §6) again when
    // its attack time changes or goes back, so the client's swing can follow the server's. After a hit, and as a stat
    // presentation (the player's slow changes with the stats; a slowed monster's "recently" ends on PresentIn).
    public static Task SendAttackerSlows(Player player) => SendAttackerSlows(player, null);

    public static Task SendAttackerSlows(Player player, uint? attackerId)
    {
        bool slows = player.Pools.AttackerSlowPct != 0;
        var tracked = player.Area.SlowedAttackers;
        double now = ProjectileWorldTime(player);
        List<uint>? retired = null;
        void Check(uint mid, SpawnedMonster m)
        {
            double hitAt = MonsterAttackHitAt(player, m);
            if (m.SwingSecondsSent is not null && hitAt + RecentlySeconds > now)
                PresentIn(player, hitAt + RecentlySeconds - now + 1e-6);
            if (m.Dead || m.Attack is not { } a)
            {
                if (m.SwingSecondsSent is not null) { m.SwingSecondsSent = null; (retired ??= []).Add(mid); }
                return;
            }
            bool sameSpeed = a.Spell ? m.Effects.CastSpeedPct == m.Mods.Effects.CastSpeedPct
                : m.Effects[Stat.AttackSpeedPlusPct] == m.Mods.Effects[Stat.AttackSpeedPlusPct];
            if (m.SwingSecondsSent is null && sameSpeed
                && (a.Spell ? m.Ailments.ShockSpeedModifiers(now).Cast == 0 : !slows || now - hitAt > RecentlySeconds)
                && m.Effects[Stat.AttackAndCastSpeedPlusPct] == m.Mods.Effects[Stat.AttackAndCastSpeedPlusPct]
                && MonsterChargesOf(m).Frenzy == 0
                && (!MonsterOnLowLife(m) || m.Effects[a.Spell ? Stat.CastSpeedPlusPctWhenOnLowLife : Stat.AttackSpeedPlusPctWhenOnLowLife] == 0)) return;
            double seconds = MonsterSwingSeconds(player, m, now);
            if (seconds == (m.SwingSecondsSent ?? a.Seconds)) return;
            m.SwingSecondsSent = seconds == a.Seconds ? null : seconds;
            if (m.SwingSecondsSent is not null)
            {
                tracked.Add(mid);
                if (hitAt + RecentlySeconds > now)
                    PresentIn(player, hitAt + RecentlySeconds - now + 1e-6);
            }
            else (retired ??= []).Add(mid);
            var current = a with { Seconds = seconds };
            // Never write InPlaceSkillStats() to the monster's entity Stats component: Stat.SkillIsNonPathing (0x4f32)
            // on the entity makes Move (0x2909) return true at 0x141e94ee4 -> 0x14193df80, routing Move into
            // current_action (+0x1b0) instead of pathing (+0x1b8) so spell-attack monsters permanently stop walking.
            SetStats(player, mid, a.Spell ? MonsterSpellEntityStats(seconds) : current.Stats());
        }
        if (attackerId is uint aid)
        {
            if (tracked.Count > 0)
                foreach (uint mid in tracked)
                {
                    if (mid == aid) continue;
                    if (player.Area.Monsters.TryGetValue(mid, out var tm)) Check(mid, tm);
                    else (retired ??= []).Add(mid);
                }
            if (player.Area.Monsters.TryGetValue(aid, out var attacker)) Check(aid, attacker);
        }
        else
        {
            foreach (var (mid, m) in player.Area.Monsters) Check(mid, m);
        }
        if (retired is not null) foreach (uint mid in retired) tracked.Remove(mid);
        return Task.CompletedTask;
    }

    internal static IReadOnlyList<(uint, int)> MonsterSpellEntityStats(double seconds)
    {
        int ms = Math.Max(1, (int)Math.Round(seconds * 1000));
        return
        [
            (Stat.BaseSpellCastTimeMs, ms),
            (Stat.VirtualBaseSpellCastTimeMs, ms),
            (Stat.HundredTimesCastsPerSecond, (int)Math.Round(100_000.0 / ms)),
        ];
    }
}
