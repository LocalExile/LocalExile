using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    sealed class ThunderTargetState { public uint LastId; }
    static readonly Store<Player, ThunderTargetState> ThunderTargets = new();

    // Retail PoE Virulence / Otherworldly Pressure decay curve: 533 ms - 12.5 ms * stacks, floored at 33 ms (1 tick).
    static double VirulenceDecayInterval(int stacks) => Math.Max(0.033, 0.533 - 0.0125 * Math.Max(0, stacks));

    static double VirulenceDropOffSpeed(IReadOnlyDictionary<uint, int> playerStats, AuraCatalog.Aura agony)
    {
        int skillDropOff = 0;
        if (agony.SkillStats is { Count: > 0 } skillStats)
            foreach (var (key, value) in skillStats)
                if (key == Stat.HeraldOfAgonyBuffDropOffSpeedPlusPct) skillDropOff += value;
        int dropOffSpeed = GolemStat(playerStats, Stat.HeraldOfAgonyBuffDropOffSpeedPlusPct) + skillDropOff;
        return Math.Max(.01, 1 + dropOffSpeed / 100.0);
    }

    static void StepVirulenceDecayLocked(Player player, double now, double speed)
    {
        var state = player.Reservations;
        while (state.Virulence > 0 && now >= state.NextVirulence)
        {
            state.Virulence--;
            state.NextVirulence += VirulenceDecayInterval(state.Virulence) / speed;
        }
    }

    internal static void EndReservationRuntimeLocked(Player player, AuraCatalog.Aura aura)
    {
        EndCatAspectRuntimeLocked(player, aura);
        EndAvianAspectLocked(player, aura);
        EndCrabAspectLocked(player, aura);
        EndSpiderAspectLocked(player, aura);
        var state = player.Reservations;
        var pending = state.Procs.Where(p => p.Skill != aura.SkillId).ToArray();
        state.Procs.Clear(); foreach (var proc in pending) state.Procs.Enqueue(proc);
        if (aura.EffectId == "HeraldOfThunder")
        {
            state.ThunderUntil = state.NextThunder = 0;
            ThunderTargets.Remove(player);
        }
        if (aura.EffectId == "HeraldOfAgony") state.Virulence = 0;
        if (aura.EffectId == HeraldHiveEffect) ClearHeraldHiveLocked(player);
        if (aura.EffectId == "TemporalRift") state.Echoes.Clear();
        foreach (var fighter in state.Fighters.Values.Where(g => g.Source == aura.SkillId).ToArray())
            RemoveReservationFighterLocked(player, fighter, AreaTime(player));
    }

    static AuraCatalog.Aura? ReservationAura(Player player, string effect)
    {
        if (player.PlayerLife == 0 || InTown(player) || player.Auras.Count == 0) return null;
        foreach (var aura in player.Auras.Values)
            if (aura.EffectId == effect) return aura;
        return null;
    }

    static int ReservationStat(Player player, AuraCatalog.Aura aura, uint name) => name is var key
        ? SkillsFor(player).EffectStats(aura.Effect, aura.Level, aura.Quality).FirstOrDefault(p => p.Item1 == key).Item2 : 0;

    public static void ReservationKill(KillContext kill)
    {
        if (!kill.PlayerKill) return;
        var player = kill.Player;
        double now = AreaTime(player);
        foreach (var aura in player.Auras.Values)
            if (player.PlayerLife > 0 && (aura.EffectId == "HeraldOfPurity"
                || aura.EffectId == "HeraldOfAsh" && kill.Monster.Overkill > 0
                || aura.EffectId == "HeraldOfIce" && kill.Monster.Ailments.Shattered))
                player.Reservations.Procs.Enqueue(new(aura.SkillId, kill.At,
                    aura.EffectId == "HeraldOfAsh" ? (uint)kill.Monster.Overkill : 0));
        if (ReservationAura(player, "HeraldOfThunder") is { } thunder
            && (kill.Monster.ShockedAtDeath ?? kill.Monster.Ailments.ShockedAtDeath(now)))
            StartThunderStormLocked(player, thunder, now);
    }

    static void ReservationShockLocked(Player player, double now, int sourceEffect)
    {
        if (player.Reservations.Secondary
            && (sourceEffect < 0 || SkillsFor(player).EffectId(sourceEffect) != "TempestShield")) return;
        if (ReservationAura(player, "HeraldOfThunder") is { } thunder)
            StartThunderStormLocked(player, thunder, now);
    }

    static void StartThunderStormLocked(Player player, AuraCatalog.Aura thunder, double now)
    {
        var state = player.Reservations;
        if (state.ThunderUntil <= now)
        {
            state.NextThunder = now;
            ThunderTargets.Remove(player);
        }
        state.ThunderUntil = now + ReservationDuration(player, thunder, Stat.BaseSkillEffectDuration, 6000);
    }

    static double ReservationDuration(Player player, AuraCatalog.Aura aura, uint name, int fallback, SupportedGem? captured = null)
    {
        var skill = captured ?? SupportedSkill(player, aura.SkillId);
        var playerStats = CharacterPlayerStats(player);
        int ms = ReservationStat(player, aura, name);
        return SkillDurationModifiers.Seconds(ms > 0 ? ms : fallback, n => GolemStat(playerStats, n), n => GolemStat(skill.Stats, n),
            DurationKinds(player, aura.Effect));
    }

    static void ReservationHitLocked(Player player, SpawnedMonster target)
    {
        if (target.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)) return;
        {
            var playerStats = CharacterPlayerStats(player);
            if (RandomRolls.Chance(GolemStat(playerStats, Stat.CreateConsecratedGroundOnHitPctVsRareOrUniqueEnemy), 100, AreaRng(player)))
            {
                double now = AreaTime(player);
                var at = target.Walk.Position(now);
                player.FlaskGrounds.Add(CreateOwnConsecratedGroundLocked(player, at, 14, now + 8, playerStats));
                PresentNearby(player);
            }
        }
        if (ReservationAura(player, "HeraldOfPurity") is { } purity && !target.Dead
            && target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
            && RandomRolls.Chance(ReservationStat(player, purity, Stat.HeraldOfLightSummonChampionOnUniqueOrRareEnemyHitPct), 100, AreaRng(player)))
            player.Reservations.Procs.Enqueue(new(purity.SkillId, target.Walk.Position(AreaTime(player))));
    }

    static void ReservationPoisonLocked(Player player, double now, bool allowSecondary = false)
    {
        if (player.Reservations.Secondary && !allowSecondary || ReservationAura(player, "HeraldOfAgony") is not { } agony) return;
        var playerStats = CharacterPlayerStats(player);
        int maximum = Math.Max(0, ReservationStat(player, agony, Stat.MaximumVirulenceStacks)
            + GolemStat(playerStats, Stat.MaximumVirulenceStacks));
        if (maximum == 0)
        {
            player.Reservations.Virulence = 0;
            return;
        }
        double speed = VirulenceDropOffSpeed(playerStats, agony);
        StepVirulenceDecayLocked(player, now, speed);
        int before = player.Reservations.Virulence;
        if (before >= maximum)
        {
            player.Reservations.Virulence = maximum;
            player.Reservations.NextVirulence = now + VirulenceDecayInterval(maximum) / speed;
            return;
        }
        int after = Math.Min(maximum, before + (before == 0 ? 2 : 1));
        double interval = VirulenceDecayInterval(after) / speed;
        player.Reservations.NextVirulence = before == 0 ? now + interval
            : Math.Min(player.Reservations.NextVirulence, now + interval);
        player.Reservations.Virulence = after;
    }

    static void ReservationWhenHitLocked(Player player, uint attacker, SpawnedMonster monster, bool blocked, double now)
    {
        if (ReservationAura(player, "ArcticArmour") is { } arctic)
        {
            var stats = CharacterPlayerStats(player);
            var own = SupportedSkill(player, arctic.SkillId).Stats;
            int Raw(uint key) => stats.GetValueOrDefault(key) + own.GetValueOrDefault(key);
            InflictedLocked(player, monster, monster.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill,
                ReservationStat(player, arctic, Stat.ArcticArmourChillWhenHitDuration) / 1000.0, now,
                key => PanelStats.Of(key, Raw), n => monster.Mods.Effects[n], stated: 30));
        }
        if (blocked && ReservationAura(player, "TempestShield") is { } tempest
            && WeaponRestricted(player, tempest.Effect) is null)
            player.Reservations.Procs.Enqueue(new(tempest.SkillId, monster.Walk.Position(now), attacker));
    }

    // Secondary damage never borrows a weapon or spell-only increases, added damage or supports.
    public static DamagePacket ReservationHitPacket(Player player, AuraCatalog.Aura aura)
    {
        if (aura.EffectId == "TempestShield") return SupportedHitFor(player, aura.SkillId, suppress: false);
        var skill = SupportedSkill(player, aura.SkillId);
        return ReservationSecondaryProfiles(player, aura, skill, CharacterPlayerStats(player))(0, 0, false, false, false, default).Hit;
    }

    static readonly (DamageType Type, uint Min, uint Max)[] GlobalAddedDamageStatIds =
    [
        (DamageType.Physical, Stat.GlobalMinimumAddedPhysicalDamage, Stat.GlobalMaximumAddedPhysicalDamage),
        (DamageType.Lightning, Stat.GlobalMinimumAddedLightningDamage, Stat.GlobalMaximumAddedLightningDamage),
        (DamageType.Cold, Stat.GlobalMinimumAddedColdDamage, Stat.GlobalMaximumAddedColdDamage),
        (DamageType.Fire, Stat.GlobalMinimumAddedFireDamage, Stat.GlobalMaximumAddedFireDamage),
        (DamageType.Chaos, Stat.GlobalMinimumAddedChaosDamage, Stat.GlobalMaximumAddedChaosDamage),
    ];

    // One proc captures the raw secondary packet and its source modifiers before selecting any target.
    static Func<long, int, bool, bool, bool, TargetContact, ReservationDamageProfile> ReservationSecondaryProfiles(Player player, AuraCatalog.Aura aura,
        SupportedGem skill, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (aura.IsHerald)
            playerStats = WithElementalOverload(player, aura.SkillId, playerStats);
        var stats = MergeSkillStats(playerStats, skill.Stats);
        int Get(uint n) => GolemStat(stats, n);
        var raw = SkillsFor(player).SecondaryHitDamage(aura.Effect, aura.Level, aura.Quality);
        double effectiveness = AddedEffectiveness(player, aura.Effect, aura.Level);
        for (int i = 0; i < GlobalAddedDamageStatIds.Length; i++)
        {
            var (type, minKey, maxKey) = GlobalAddedDamageStatIds[i];
            int minAdded = Get(minKey), maxAdded = Get(maxKey);
            if (minAdded != 0 || maxAdded != 0)
                raw = raw.Add(type, new(minAdded * effectiveness, maxAdded * effectiveness));
        }
        var conversion = DamageStats.Conversion(stats, Stats, attack: null);
        var modifiers = skill.Supports.SelectMany(s => s.Stats)
            .Select(s => (s.Key, s.Value)).ToArray();
        var types = Supports.Of(aura.Effect)?.Types.ToHashSet();
        int herald = aura.IsHerald ? Get(Stat.DamagePlusPctWithHeraldSkills) : 0;
        double loneHitMore = aura.IsHerald ? LoneMessengerHeraldHitMore(Get) : 1;
        double loneDotMore = aura.IsHerald ? LoneMessengerHeraldDotMore(Get) : 1;
        double farewellMore = HeraldLifeReservationDamageMore(player, aura, stats);
        bool cacheBaseline = Get(Stat.BaseAllAilmentDurationPlusPctIfYouHaveNotAppliedThatAilmentRecently) == 0
            && Get(Stat.PoisonDurationPlusPctPerPoisonAppliedRecently) == 0;
        ReservationDamageProfile? baselineProfile = null;
        return (increased, webs, ignited, bleeding, lowLife, contact) =>
        {
            bool isBaseline = cacheBaseline && increased == 0 && webs == 0 && !ignited && !bleeding && !lowLife && contact.Equals(default);
            if (isBaseline && baselineProfile is not null) return baselineProfile;
            int TargetStat(uint name) => TypedTargetDamageStat(Get, name, ignited, bleeding, lowLife, attack: false);
            int HitStat(uint name) => TargetHitStat(name, TargetStat(name), contact);
            var target = TargetModifiers(Get, lowLife, contact: contact);
            increased += herald + SpiderDamageIncrease(Get, webs);
            var woven = SpiderRawDamage(raw, Get, webs, effectiveness);
            var hitRaw = contact.AddedPhysical.IsZero ? woven
                : woven.Add(DamageType.Physical, contact.AddedPhysical.Scale(effectiveness));
            var hit = PlayerHitDamage.Resolve(hitRaw, HitStat, conversion,
                spell: false, area: aura.EffectId != "HeraldOfThunder", secondary: true,
                supportModifiers: modifiers, skillTypes: types, additionalIncreased: increased + target.HitIncrease);
            hit = ApplyRoilingTempest(hit, TargetStat);
            var rows = AilmentPanelStats.Compute(new("secondary", Spell: false) { CapturePoisonAgainstVines = true }, woven, conversion, TargetStat,
                increased + target.AilmentIncrease);
            var ignite = WithIgniteSpread(IgniteSettingsFrom(rows, "secondary", TargetStat, player),
                playerStats, skill.Stats, spell: false, hand: "secondary");
            var poison = PoisonSettingsFrom(rows, "secondary", TargetStat, player: player);
            // Covered in Spiders: no SkillDamageContext here, and the ailment rows above already hold it.
            double hitMore = target.HitMore * loneHitMore * farewellMore
                * CoveredInSpidersMore(Get(Stat.CoveredInSpidersDamagePlusPctFinal));
            double ailmentMore = target.AilmentMore * loneDotMore * farewellMore;
            if (hitMore != 1) hit = hit.Scale(hitMore);
            var result = ailmentMore == 1 ? new ReservationDamageProfile(hit, ignite, MonsterIgnites.Settings.None, poison)
                : new ReservationDamageProfile(hit, RepeatAilment(ignite, ailmentMore), MonsterIgnites.Settings.None,
                    RepeatAilment(poison, ailmentMore));
            if (isBaseline) baselineProfile = result;
            return result;
        };
    }

    /// <summary>The immutable hit and damaging-ailment outputs selected for one reservation contact.</summary>
    public sealed record ReservationDamageProfile(DamagePacket Hit, MonsterIgnites.Settings Ignite,
        MonsterIgnites.Settings Bleed, MonsterPoisons.Settings Poison);

    // skill and playerStats: the caller's own (a Herald proc runs per kill; the radius builds no stats of its own).
    static double ReservationRadius(Player player, AuraCatalog.Aura aura, int fallback, SupportedGem skill,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        int basis = ReservationStat(player, aura, Stat.ActiveSkillBaseAreaOfEffectRadius);
        return SkillRadius(player, basis > 0 ? basis : fallback, skill.Stats, spell: false, aura.Effect, playerStats);
    }

    // One synchronous drain, one cache per Herald. Reuses the cached SupportedGem, radius, damage profile, and
    // ailment context across procs in the drain while aura, stats, pools, walk/phasing/light state, inventory
    // (item/gem revisions), ActiveSkillSet / skill-hook revisions, and per-skill projections (Cruelty/Master Distiller/etc.)
    // remain unchanged. Never reuse a target list across hits or a nested drain.
    sealed class HeraldBurst
    {
        AuraCatalog.Aura? source;
        ActiveSkillSet? activeSkills;
        SupportedGem? baseGem;
        SupportedGem? gem;
        IReadOnlyDictionary<uint, int>? stats;
        long statsVersion = -1;
        CharacterStats.Pools? pools;
        long stationary;
        bool phased;
        int mapLight;
        PlayerInventories? inventory;
        long itemChanges;
        long gemContent;
        long skillHooksRev;
        public double Radius, ArtRadius;
        public Func<long, int, bool, bool, bool, TargetContact, ReservationDamageProfile>? Secondary;
        public HitAilmentContext? AilmentContext;
        public double AilmentContextArea = double.NaN;
        public int AilmentGalvanicChance;
        public int AilmentGalvanicDuration;
        public int AilmentEffectRulesRev;
        public int AilmentEffectConfigureVer;
        public long AilmentCombatEventsRev;
        public int AilmentMonstersVersion;
        public bool AilmentCorruptingFever;
        public BlindHitInput Blind;
        public GameEvents.OutgoingDamageCache? OutgoingDamage;
        public readonly List<EntityId> Nearby = [];
        public readonly List<(uint Id, SpawnedMonster Monster, double Distance)> Contacts = [];

        public SupportedGem Prepare(Player player, AuraCatalog.Aura aura)
        {
            var current = CharacterPlayerStats(player);
            long currentStatsVersion = PlayerStatVersion(player, current);
            long walk = StationaryWalkToken(player);
            var items = ItemsOf(player);
            int light = MapModsOf(player)?.Get(Stat.MapPlayerLightRadiusPlusPct) ?? 0;
            long hooksRev = GameHooks.SkillHooksRevision;
            var currentActive = CurrentActiveSkills(player);
            SupportedGem resolvedBase;
            if (baseGem is not null && currentActive is not null && ReferenceEquals(activeSkills, currentActive)
                && ReferenceEquals(source, aura) && skillHooksRev == hooksRev)
                resolvedBase = baseGem;
            else
                resolvedBase = BaseSupportedSkill(player, aura.SkillId);
            var skill = ProjectSupportedSkill(player, aura.SkillId, resolvedBase);
            if (gem is not null && ReferenceEquals(gem, skill) && ReferenceEquals(source, aura)
                && currentStatsVersion >= 0 && statsVersion == currentStatsVersion && ReferenceEquals(stats, current)
                && ReferenceEquals(pools, player.Pools) && walk == stationary && phased == player.IsPhasing
                && mapLight == light && ReferenceEquals(inventory, items) && itemChanges == items.Changes
                && gemContent == items.GemContent && skillHooksRev == hooksRev)
            {
                activeSkills = currentActive;
                baseGem = resolvedBase;
                return gem;
            }
            (source, activeSkills, baseGem, gem, stats, statsVersion, pools, stationary) = (aura, currentActive, resolvedBase, skill, current, currentStatsVersion, player.Pools, walk);
            (phased, mapLight, inventory, itemChanges, gemContent, skillHooksRev) = (player.IsPhasing, light, items, items.Changes, items.GemContent, hooksRev);
            Secondary = null;
            AilmentContext = null;
            OutgoingDamage = null;
            int basis = ReservationStat(player, aura, Stat.ActiveSkillBaseAreaOfEffectRadius);
            bool ice = aura.EffectId == "HeraldOfIce";
            Radius = SkillRadius(player, basis > 0 ? basis : ice ? 32 : 10, skill.Stats, false, aura.Effect, current);
            ArtRadius = ice && basis <= 0 ? SkillRadius(player, 12, skill.Stats, false, aura.Effect, current) : Radius;
            return skill;
        }
    }

    // Returns whether the contact also struck the owner, for the outer tick's resource and death publication.
    internal static bool ReservationDamageLocked(Player player,
        AuraCatalog.Aura aura, (int X, int Y) at, double now, uint target = 0, SupportedGem? captured = null) =>
        ReservationDamageLocked(player, aura, at, now, target, captured, null);

    static bool ReservationDamageLocked(Player player, AuraCatalog.Aura aura, (int X, int Y) at, double now,
        uint target, SupportedGem? captured, HeraldBurst? burst)
    {
        using var statScope = new PlayerStatScope(player);
        var skill = captured ?? SupportedSkill(player, aura.SkillId);
        bool thunder = aura.EffectId == "HeraldOfThunder";
        bool tempest = aura.EffectId == "TempestShield";
        if (!skill.RequirementsMet || skill.Effect != aura.Effect
            || SkillsFor(player).EffectId(skill.Effect) != aura.EffectId
            || tempest && WeaponRestricted(player, aura.Effect) is not null)
        {
            if (thunder) player.Reservations.NextThunder = now + .25;
            return false;
        }
        var playerStats = CharacterPlayerStats(player);
        if (thunder)
        {
            double frequency = 1 + ((long)ReservationStat(player, aura, Stat.HeraldOfThunderBoltFrequencyPlusPct)
                + playerStats.GetValueOrDefault(Stat.HeraldOfThunderBoltFrequencyPlusPct)) / 100.0;
            double interval = ReservationStat(player, aura, Stat.HeraldOfThunderBoltBaseFrequency) / 1000.0;
            player.Reservations.NextThunder = now + Math.Max(.05, interval / Math.Max(.01, frequency));
        }
        int selfDamage = thunder ? playerStats.GetValueOrDefault(Stat.TakeXLightningDamageWhenHeraldOfThunderHitsAnEnemy) : 0;
        bool selfHit = false;
        long additionalIncreased = PlayerHitDamage.VsBlindedDamageStat is var key
            ? (long)playerStats.GetValueOrDefault(key) + skill.Stats.GetValueOrDefault(key) : 0;
        double radius = burst?.Radius ?? ReservationRadius(player, aura, tempest ? 60 : 32, skill, playerStats);
        if (burst is not null)
        {
            // Match MonstersNear + stable OrderBy(distance). A prior shatter can change visibility,
            // position or life, so refill the scratch lists before each explosion.
            burst.Nearby.Clear();
            burst.Contacts.Clear();
            if (player.Area.Driven && now >= player.Area.Grid.HistoryStart)
            {
                player.Area.Grid.NearWalkers(at, (int)Math.Ceiling(radius) + GameArea.WalkSlack, burst.Nearby);
                for (int i = 0; i < burst.Nearby.Count; i++)
                {
                    uint id = burst.Nearby[i].Value;
                    if (!player.Area.Monsters.TryGetValue(id, out var monster) || !Available(id, monster)) continue;
                    var position = monster.Walk.Position(now);
                    double distance = Dist(position, at);
                    if (distance <= radius && MeleeArcSight(player, at, position))
                        burst.Contacts.Add((id, monster, id == target ? -1 : distance));
                }
            }
            else
            {
                foreach (var (id, monster) in player.Area.Monsters)
                {
                    if (!Available(id, monster)) continue;
                    var position = monster.Walk.Position(now);
                    double distance = Dist(position, at);
                    if (distance <= radius && MeleeArcSight(player, at, position))
                        burst.Contacts.Add((id, monster, id == target ? -1 : distance));
                }
            }
            if (burst.Contacts.Count == 0) return false;
            burst.Contacts.Sort(static (a, b) =>
            {
                int order = a.Distance.CompareTo(b.Distance);
                return order != 0 ? order : a.Id.CompareTo(b.Id);
            });
        }
        Func<long, int, bool, bool, bool, TargetContact, ReservationDamageProfile> targetProfile;
        bool contactDamage = HasContactDamage(playerStats.GetValueOrDefault);
        if (tempest)
        {
            if (SupportedHitInputsFor(player, aura.SkillId, capturedGem: skill) is not { } inputs) return false;
            ReservationDamageProfile Profile(long increased) => new(
                SupportedHitFrom(inputs, suppress: true, additionalIncreased: increased),
                SupportedIgnite(player, aura.SkillId, spell: true, playerStats, additionalIncreased: increased,
                    capturedInputs: inputs),
                SupportedBleed(player, aura.SkillId, spell: true, playerStats, additionalIncreased: increased,
                    capturedInputs: inputs),
                SupportedPoison(player, aura.SkillId, spell: true, playerStats, additionalIncreased: increased,
                    capturedInputs: inputs));
            var normalProfile = Profile(0);
            var blindedProfile = additionalIncreased == 0 ? normalProfile : Profile(additionalIncreased);
            var spider = CaptureSpiderDamage(player, inputs, AddedEffectiveness(player, aura.Effect, aura.Level),
                context: true, local: null, bow: false, offHand: false, forMarkedTarget: true);
            targetProfile = (increase, webs, ignited, bleeding, lowLife, contact) =>
            {
                if (spider is null || !spider.HasTargetConditions && contact.AddedPhysical.IsZero)
                    return increase == 0 ? normalProfile : blindedProfile;
                var woven = SpiderDamageProfile(spider, webs, increase != 0, ignited, bleeding, lowLife,
                    maimed: false, contact: contact, random: AreaRng(player));
                return new(woven.Hit, woven.Ignite, woven.Bleed, woven.Poison);
            };
        }
        else
        {
            // Only the immutable source is shared. Ailment duration and target conditions are read per hit.
            targetProfile = burst?.Secondary ?? ReservationSecondaryProfiles(player, aura, skill, playerStats);
            if (burst is not null) burst.Secondary = targetProfile;
        }
        bool Available(uint id, SpawnedMonster monster) => monster is
            { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, NonTargetable: false }
            && !MonsterAsleep(player, id);
        var hydro = thunder ? player.ProjectileRuntime : null;
        var candidates = tempest ? TempestContacts() : AreaContacts();

        IEnumerable<(uint Id, SpawnedMonster? Monster, (int X, int Y) Origin)> AreaContacts()
        {
            if (burst is not null)
            {
                foreach (var (id, monster, _) in burst.Contacts) yield return (id, monster, at);
                yield break;
            }
            if (thunder)
            {
                // Retail PoE strikes a random eligible target in range (avoiding repeating the previous target when
                // others are available); explicit target != 0 still wins if eligible.
                var rng = AreaRng(player);
                uint lastId = ThunderTargets.TryGetValue(player, out var history) ? history.LastId : 0;
                uint pickedId = 0, fallbackId = 0;
                SpawnedMonster? pickedMonster = null, fallbackMonster = null;
                (int X, int Y) pickedOrigin = at, fallbackOrigin = at;
                int eligible = 0;
                bool hasFallback = false;
                void Offer(uint id, SpawnedMonster? monster, (int X, int Y) origin)
                {
                    if (lastId != 0 && id == lastId)
                    {
                        hasFallback = true;
                        fallbackId = id;
                        fallbackMonster = monster;
                        fallbackOrigin = origin;
                        return;
                    }
                    if (eligible++ == 0 || rng.Next(eligible) == 0)
                    {
                        pickedId = id;
                        pickedMonster = monster;
                        pickedOrigin = origin;
                    }
                }
                foreach (var (id, monster) in player.Area.MonstersNear(at, radius))
                {
                    if (!Available(id, monster)) continue;
                    var pos = monster.Walk.Position(now);
                    if (Dist(pos, at) > radius || !MeleeArcSight(player, at, pos)) continue;
                    if (target != 0 && id == target)
                    {
                        ThunderTargets.GetOrCreateValue(player).LastId = id;
                        yield return (id, monster, at);
                        yield break;
                    }
                    Offer(id, monster, at);
                }
                if (hydro?.ReadyHydrosphere() is { } sphere && Dist(sphere.At, at) <= radius
                    && MeleeArcSight(player, at, sphere.At))
                {
                    if (target != 0 && sphere.Id == target)
                    {
                        ThunderTargets.GetOrCreateValue(player).LastId = sphere.Id;
                        yield return (sphere.Id, null, sphere.At);
                        yield break;
                    }
                    Offer(sphere.Id, null, sphere.At);
                }
                if (eligible > 0)
                {
                    ThunderTargets.GetOrCreateValue(player).LastId = pickedId;
                    yield return (pickedId, pickedMonster, pickedOrigin);
                }
                else if (hasFallback)
                {
                    ThunderTargets.GetOrCreateValue(player).LastId = fallbackId;
                    yield return (fallbackId, fallbackMonster, fallbackOrigin);
                }
                yield break;
            }
            var nearby = player.Area.MonstersNear(at, radius)
                // Walls block the bolt and the explosions, as for other area hits (MeleeArcSight from the hit's centre).
                .Where(p => Available(p.Key, p.Value) && Dist(p.Value.Walk.Position(now), at) <= radius
                    && MeleeArcSight(player, at, p.Value.Walk.Position(now)))
                .OrderBy(p => target != 0 && p.Key == target ? -1 : Dist(p.Value.Walk.Position(now), at));

            foreach (var (id, monster) in nearby)
                yield return (id, monster, at);
        }

        IEnumerable<(uint Id, SpawnedMonster? Monster, (int X, int Y) Origin)> TempestContacts()
        {
            if (target == 0 || !player.Area.Monsters.TryGetValue(target, out var first) || !Available(target, first))
                yield break;
            int chains = FinalChainCount(GolemStat(skill.Stats, Stat.NumberOfChains),
                GolemStat(skill.Stats, Stat.SupportChainCountPlusPctFinal));
            var centre = first.Walk.Position(now);
            yield return (target, first, player.Walk.Position(now));
            if (chains == 0) yield break;
            var hit = new HashSet<uint> { target };
            for (int chain = 0; chain < chains; chain++)
            {
                uint nextId = 0;
                SpawnedMonster? next = null;
                double nearest = radius;
                foreach (var (id, monster) in player.Area.MonstersNear(centre, radius))
                {
                    if (hit.Contains(id) || !Available(id, monster)) continue;
                    double distance = Dist(centre, monster.Walk.Position(now));
                    if (distance > nearest || distance == nearest && next is not null && id >= nextId) continue;
                    nextId = id;
                    next = monster;
                    nearest = distance;
                }
                if (next is null) yield break;
                hit.Add(nextId);
                var origin = centre;
                centre = next.Walk.Position(now);
                yield return (nextId, next, origin);
            }
        }

        bool spell = tempest;
        bool herald = IsHeraldAura(aura.EffectId);
        int Player(uint n) => GolemStat(playerStats, n);
        int Own(uint n) => GolemStat(skill.Stats, n);
        var weapons = spell ? default : WeaponProfileFor(player, activeSet: true);
        int baseCritChance = spell ? SupportedCriticalChance(player, aura.SkillId)
            : SecondaryCriticalChance(SkillsFor(player).SpellCritChance(aura.Effect, aura.Level), weapons, Player, Own,
                herald: herald, extraIncrease: SkillTypeCriticalIncrease(player, skill, Player, Own));
        int baseCritMultiplier = spell ? SupportedCriticalMultiplier(player, aura.SkillId)
            : SupportedCriticalMultiplier(player, skill, hitWeapon: null, playerStats, weapons: weapons, forceSecondary: true);
        int hypothermia = Own(Stat.SupportHypothermiaDamagePlusPctVsChilledEnemiesFinal);
        bool neverAnyAilment = Own(Stat.NeverAnyAilment) != 0;
        int cannotPenOrIgnore = Math.Max(Player(Stat.CannotPenetrateOrIgnoreElementalResistances), Own(Stat.CannotPenetrateOrIgnoreElementalResistances));
        bool elementalUsesLowest = Player(Stat.ElementalDamageResistedByLowestElementalResistance) != 0;
        var penetration = Penetration.Of(playerStats, Stats, attack: false, skill.Stats);
        HitResistances.Mods? tempestResistMods = tempest ? HitResistMods(playerStats, skill.Stats) : null;
        LeechSources? leech = tempest ? HitLeechSources(playerStats, attack: false, skill.Stats)
            : SecondaryHitLeechSources(playerStats, skill.Stats);
        var hitRolls = HitRollsFor(playerStats).ForSkill(Own, spell,
            elementalSkill: IsElementalSkill(player, aura.Effect), area: SkillsFor(player).IsArea(aura.Effect));
        IReadOnlyDictionary<uint, int> ailmentSkillStats = thunder
            ? new Dictionary<uint, int>(skill.Stats) { [Stat.NeverShock] = 1 }
            : skill.Stats;
        BlindHitInput blindInput;
        HitAilmentContext? ailmentCtx = null;
        double ailmentArea = 0;
        int ailmentGalvanicChance = 0, ailmentGalvanicDuration = 0, ailmentFxRev = 0, ailmentFxConfigureVer = 0, ailmentMonstersVer = 0;
        long ailmentCombatRev = 0;
        bool ailmentCorruptingFever = false;
        void EnsureCurrentAilmentContext()
        {
            var galvanic = player.ProjectileRuntime?.GalvanicShockBonus() ?? default;
            int fxRev = EffectRules.Revision;
            int fxConfigureVer = EffectRules.PlayerConfigureVersion(player);
            long combatRev = GameEvents.Combat.Revision;
            int monstersVer = player.Area.MonstersVersion;
            bool corruptingFever = CorruptingFevers.TryGetValue(player, out var cf) && cf.Active;
            if (ailmentCtx is not null
                && ailmentGalvanicChance == galvanic.Chance
                && ailmentGalvanicDuration == galvanic.Duration
                && ailmentFxRev == fxRev
                && ailmentFxConfigureVer == fxConfigureVer
                && ailmentCombatRev == combatRev
                && ailmentMonstersVer == monstersVer
                && ailmentCorruptingFever == corruptingFever)
                return;
            ailmentCtx = BuildHitAilmentContext(player, playerStats, skill.Stats, ailmentSkillStats,
                blindInput, 0, spell, 0, ailmentArea,
                false, 0, aura.EffectId, secondaryHit: !spell);
            (ailmentGalvanicChance, ailmentGalvanicDuration, ailmentFxRev, ailmentFxConfigureVer,
                ailmentCombatRev, ailmentMonstersVer, ailmentCorruptingFever) =
                (galvanic.Chance, galvanic.Duration, fxRev, fxConfigureVer, combatRev, monstersVer, corruptingFever);
            if (burst is not null)
            {
                burst.AilmentContext = ailmentCtx;
                burst.AilmentContextArea = ailmentArea;
                burst.AilmentGalvanicChance = galvanic.Chance;
                burst.AilmentGalvanicDuration = galvanic.Duration;
                burst.AilmentEffectRulesRev = fxRev;
                burst.AilmentEffectConfigureVer = fxConfigureVer;
                burst.AilmentCombatEventsRev = combatRev;
                burst.AilmentMonstersVersion = monstersVer;
                burst.AilmentCorruptingFever = corruptingFever;
            }
        }
        ailmentArea = AilmentArea(key => playerStats.GetValueOrDefault(key),
            key => ailmentSkillStats.GetValueOrDefault(key), spell);
        if (burst is not null)
        {
            if (burst.AilmentContext is not null && burst.AilmentContextArea == ailmentArea)
            {
                blindInput = burst.Blind;
                ailmentCtx = burst.AilmentContext;
                ailmentGalvanicChance = burst.AilmentGalvanicChance;
                ailmentGalvanicDuration = burst.AilmentGalvanicDuration;
                ailmentFxRev = burst.AilmentEffectRulesRev;
                ailmentFxConfigureVer = burst.AilmentEffectConfigureVer;
                ailmentCombatRev = burst.AilmentCombatEventsRev;
                ailmentMonstersVer = burst.AilmentMonstersVersion;
                ailmentCorruptingFever = burst.AilmentCorruptingFever;
            }
            else
            {
                burst.Blind = spell ? BlindHitInput.Capture(playerStats, ailmentSkillStats)
                    : BlindHitInput.CaptureSecondary(playerStats, ailmentSkillStats);
                blindInput = burst.Blind;
            }
            EnsureCurrentAilmentContext();
        }
        else
        {
            blindInput = spell ? BlindHitInput.Capture(playerStats, ailmentSkillStats)
                : BlindHitInput.CaptureSecondary(playerStats, ailmentSkillStats);
            EnsureCurrentAilmentContext();
        }
        Cull cullNormal = Cull.Of(playerStats, skill.Stats, false, spell, weaponHit: false);
        Cull cullCrit = Cull.Of(playerStats, skill.Stats, true, spell, weaponHit: false);
        GameEvents.OutgoingDamageCache? localOutgoingCache = null;
        player.Reservations.Secondary = true;
        try
        {
            foreach (var (id, m, origin) in candidates)
            {
                if (m is null)
                {
                    var random = AreaRng(player);
                    bool boltCrit = RollCriticalStrikeCore(player, baseCritChance, out bool boltTwiceCritical, skill.Stats,
                        attack: false, spell, skillRoll: null, playerStats, forced: false, random: random);
                    var normalProfile = targetProfile(0, 0, false, false, false, default);
                    int boltMultiplier = boltCrit ? BifurcatedCriticalMultiplier(baseCritMultiplier, boltTwiceCritical) : 100;
                    var rolledBolt = hitRolls.RollBeforeDamageMultiplier(normalProfile.Hit, random)
                        .Scale(boltCrit ? boltMultiplier / 100.0 : 1);
                    rolledBolt = hitRolls.ForCriticalStrike(boltCrit, playerStats, skill.Stats)
                        .ApplyDamageMultiplier(rolledBolt, random);
                    if (neverAnyAilment) rolledBolt = DamagePacket.Empty;
                    if (hydro?.HitHydrosphere(id, rolledBolt, boltCrit, playerStats, ailmentSkillStats, random) == true)
                        ShowHeraldOfThunderStrikeLocked(player, aura, origin, id);
                    continue;
                }
                if (m.Hostile != true || m.Dead || m.Life == 0 || m.Invulnerable || m.NonTargetable || m.Asleep
                    || MonsterAsleep(player, id)
                    || !player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, m)) continue;
                int blockedPct = -1;
                if (tempest && MonsterBlocks(m, AreaRng(player), spell: true, now, skill.Stats, playerStats, player.Id))
                {
                    var atBlock = m.Walk.Position(now);
                    player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionHit(player.Id, 0xffff, id,
                        flags: MonsterHitFlags(blocked: true, critical: false), kind: 0x03,
                        angle: HitAngle(atBlock.X - origin.X, atBlock.Y - origin.Y)),
                        aura.Name + " blocked hit", id, m, WorldId: player.Id));
                    blockedPct = MonsterBlockedDamagePct(m);
                    if (blockedPct == 0) continue;
                }
                // Select the target profile before applying this contact's own Blind or Chill.
                bool targetWasBlinded = Blinded(player, id, now);
                var contact = contactDamage ? ContactDamage(player, m, now, playerStats) : default;
                var poachers = PoachersAddedPhysical(m, now);
                if (!poachers.IsZero) contact = contact with { AddedPhysical = poachers };
                var profile = targetProfile(targetWasBlinded ? additionalIncreased : 0, m.SpiderWebs.Count(now),
                    m.Ignites.IgnitedAt(now), m.Bleeds.IgnitedAt(now), EnemyOnLowLife(m), contact);
                var targetPacket = profile.Hit;
                if (hypothermia != 0 && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0)
                    targetPacket = targetPacket.Scale(Math.Max(0, 1 + hypothermia / 100.0));
                List<byte[]>? ignited = null;
                string? igniteLog = null;
                int criticalChance = baseCritChance + BrittleCriticalChance(m, now);
                bool twiceCritical = false;
                bool critical = CanCritTarget(m, playerStats, now)
                    && RollCriticalStrikeCore(player, criticalChance, out twiceCritical, skill.Stats, attack: false,
                        spell, skillRoll: null, playerStats, forced: false, random: AreaRng(player));
                int multiplier = critical ? BifurcatedCriticalMultiplier(baseCritMultiplier, twiceCritical) : 100;
                var rolled = hitRolls.RollBeforeDamageMultiplier(targetPacket, AreaRng(player)).Scale(critical ? multiplier / 100.0 : 1);
                rolled = hitRolls.Against(m, now).ForCriticalStrike(critical, playerStats, skill.Stats)
                    .ApplyDamageMultiplier(rolled, AreaRng(player));
                rolled = burst is not null
                    ? GameEvents.WithOutgoingDamageCached(ref burst.OutgoingDamage, player, playerStats, m, rolled)
                    : GameEvents.WithOutgoingDamageCached(ref localOutgoingCache, player, playerStats, m, rolled);
                rolled = HitRollModifiers.ApplyStrikeDamage(rolled, critical, playerStats);
                bool invertElemental = hitRolls.InvertsResistance(AreaRng(player));
                var mitigated = MitigateMonsterHit(m, rolled, now, PenetrationAgainst(player, id, now, penetration),
                    cannotPenetrateOrIgnore: cannotPenOrIgnore,
                    elementalUsesLowestResistance: elementalUsesLowest,
                    invertElemental: invertElemental, hitMods: tempestResistMods, strike: new(Critical: tempest && critical, Attack: false));
                int witheredElemental = WitheredElementalHitTaken(m, player.Id, now, playerStats);
                var takenRules = new HitTakenRules(0, witheredElemental, false, Secondary: !spell);
                int damage = MonsterTakesMitigated(m, mitigated, spell, now, random: AreaRng(player),
                    additionalElementalTakenPct: witheredElemental, secondary: !spell);
                int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell, now, damage, takenRules);
                uint lifeBefore = m.Life;
                var cull = critical ? cullCrit : cullNormal;
                if (blockedPct > 0)
                {
                    ApplyMonsterBlockedDamageLocked(player, m, blockedPct, damage, chaosDamage, now, cannotKill: cull.PreventsKill(m, now), skillStats: skill.Stats);
                    continue;
                }
                // Before the hit is applied: its stun can give it Culling Strike.
                double arctic = MonsterArcticArmourFactor(m, ProjectileWorldTime(player));
                StunHit? stun = tempest
                    ? OwnerStun(player, skill.Effect, m, MonsterArcticInt(damage, arctic), mitigated, melee: false, spell: true,
                        critical, playerStats, skill.Stats)
                    : OwnerStun(player, skill.Effect, m, MonsterArcticInt(damage, arctic), mitigated, melee: false,
                        spell: false, critical, playerStats, skill.Stats, localStunReduction: 0, weaponClass: "", secondary: true);
                if (stun is { } rolledStun)
                {
                    cull = StunCullsLocked(ref rolledStun, cull, m, playerStats, skill.Stats, now, AreaRng(player));
                    stun = rolledStun;
                }
                Action? onAccepted = leech is { } sources && damage > 0
                    ? () => LeechOnHitTargetLocked(player, m,
                        MonsterArcticPacket(MonsterTakenComponents(m, mitigated, spell, now, takenRules), arctic),
                        MonsterArcticInt(damage, arctic), sources, id, critical)
                    : null;
                if (ApplyMonsterHitCoreLocked(player, m, damage, null, null, null, cull, playerStats, chaosDamage,
                        critical: critical, onAccepted: onAccepted, breakdown: mitigated) is not { } hit) continue;
                if (damage > 0) ReservationHitLocked(player, m);
                if (herald)
                {
                    SoulEaterHit(player, m);
                    if (critical)
                    {
                        MaybeCreateProfaneGroundLocked(player, m.Walk.Position(now), playerStats);
                        if (RandomRolls.Chance(Own(Stat.AddPowerChargeOnCriticalStrikePct), 100, AreaRng(player)))
                            ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Power, 1,
                                Stats.Name(Stat.AddPowerChargeOnCriticalStrikePct)));
                    }
                    if (ElementalOverloadCritLocked(player, aura.SkillId, aura.EffectId, playerStats, critical) is { } overload)
                    {
                        player.Minions.OutputQueue.Add(new(overload, "Elemental Overload from " + aura.Name, WorldId: player.Id));
                        targetProfile = ReservationSecondaryProfiles(player, aura, skill, playerStats);
                        if (burst is not null) burst.Secondary = targetProfile;
                    }
                }
                ApplyMonsterReflectToPlayerLocked(player, id, m, MonsterArcticPacket(mitigated, arctic),
                    MonsterArcticInt(damage, arctic), critical, now, playerStats,
                    skill.Stats, takenRules, spell, secondary: !spell);
                if (tempest)
                {
                    ArcaneSurgeOnSpellHitLocked(player, playerStats, m);
                    player.RecentEvents.RecordCriticalOutcome(now, critical);
                    CrueltyOnHitLocked(player, aura.SkillId, MonsterArcticInt(damage, arctic), lifeBefore, m.MaxLife, skill.Stats, now);
                    PhantasmsOnHitLocked(player, m, aura.SkillId, now, AreaRng(player), skill: skill.Stats);
                    ChargesOnHit(player, m, critical, spell: true, skill.Effect, skill.Level, skill.Quality,
                        melee: false, primary: id == target, skillStats: skill.Stats);
                    if (ElementalOverloadCritLocked(player, aura.SkillId, aura.EffectId, playerStats, critical) is { } eoPacket)
                        player.Minions.OutputQueue.Add(new(eoPacket, "Elemental Overload from Tempest Shield", WorldId: player.Id));
                }
                if (critical && herald) player.RecentEvents.Record(StatConditions.CritWithHerald, now);
                bool heraldKill = herald && hit.Life == 0;
                if (heraldKill) DevourOnKill(player, m, skill.Stats);
                if (hit.StageStarts)
                { CommitBossStage(player, id, m, now); hit = hit with { StageStarts = false }; }
                EnsureCurrentAilmentContext();
                AilmentsOnHitLocked(player, id, m, mitigated, spell, critical, 100, playerStats, ailmentSkillStats, now,
                    AreaRng(player), attackGains: default, projectileDamage: false, projectileFreezeChance: 0,
                    sourceEffect: skill.Effect, poison: profile.Poison, blind: blindInput, context: ailmentCtx,
                    secondaryHit: !spell);
                if (herald)
                    CursesOnHitLocked(player, m, aura.SkillId, spell: false, now, ailmentSkillStats, playerStats,
                        playerHit: false, ownHit: false, random: AreaRng(player), allowSecondaryHextouch: true);
                if (!neverAnyAilment)
                {
                    if (m.Life == 0)
                        KillIgnitedLocked(player, m, profile.Ignite, critical, now, playerStats: playerStats, skillStats: ailmentSkillStats);
                    if (m.Life > 0 && (critical ? profile.Ignite.CriticalMax : profile.Ignite.Max) > 0
                        && IgniteOnHitLocked(player, id, m, profile.Ignite, critical, now, default(AttackAilmentGains), out _,
                            playerStats: playerStats, skillStats: ailmentSkillStats) is { } packets)
                        (ignited, igniteLog) = (packets, IgnitedLog(id, m, critical, now));
                }
                var to = m.Walk.Position(now);
                if (thunder) ShowHeraldOfThunderStrikeLocked(player, aura, to, id);
                ushort stunMs = RollActionHitRecoveryLocked(player, id, m, stun ?? new(damage), now, AreaRng(player));
                ushort hitFlags = (ushort)(MonsterHitFlags(blocked: false, critical)
                    | (stunMs > 0 ? InstanceProtocol.ActionHitStun : 0)
                    | (hit.Life == 0 ? InstanceProtocol.ActionHitKillingBlow : 0));
                // Immediate kind 3 before the life update reaches the client's result consumer; 0xfffe/0xffff have no
                // consuming action, and even 0xfffe avoids 3.29.3c FUN_141e97e20 ES stun suppression ((seq * 0x41a7) & 1).
                player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionHit(player.Id, (ushort)(stunMs > 0 ? 0xfffe : 0xffff), id,
                    flags: hitFlags, kind: 0x03, code: HitCode(mitigated),
                    angle: HitAngle(to.X - origin.X, to.Y - origin.Y), u34: stunMs),
                    aura.Name + " triggered hit", id, m, WorldId: player.Id));
                CommitAcceptedHitLocked(player, id, m, hit, damage, now, aura.Name, playerKill: true, deferKill: heraldKill, stun: default(StunHit), skill: skill.Stats);
                if (heraldKill)
                {
                    if (ConsumeDevouredCorpseLocked(player, id, m, now))
                        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(id), "corpse devoured by " + aura.Name,
                            WorldId: id, RemovesObject: true));
                    CommitAcceptedKillLocked(player, id, m, now, playerKill: true, chargeBatch: null, killerId: 0, skill: skill.Stats);
                }
                if (selfDamage > 0)
                {
                    ApplySelfHitLocked(player, DamagePacket.Of(DamageType.Lightning, selfDamage, selfDamage), now);
                    selfHit = true;
                }
                if (ignited is { } packetsToSend)
                    for (int i = 0; i < packetsToSend.Count; i++)
                        player.Minions.OutputQueue.Add(new(packetsToSend[i],
                            i == packetsToSend.Count - 1 ? igniteLog : null, id, m, WorldId: id));
            }
        }
        finally { player.Reservations.Secondary = false; }
        return selfHit;
    }

    public static void ReservationAshLocked(Player player, AuraCatalog.Aura aura, (int X, int Y) at, uint overkill, double now) =>
        ReservationAshLocked(player, aura, at, overkill, now, SupportedSkill(player, aura.SkillId));

    static void ReservationAshLocked(Player player, AuraCatalog.Aura aura, (int X, int Y) at, uint overkill, double now, SupportedGem skill, double? capturedRadius = null)
    {
        var playerStats = CharacterPlayerStats(player);
        int Get(uint n) => GolemStat(skill.Stats, n) + GolemStat(playerStats, n);
        if (DamageStats.ProhibitedOverTime(DamageType.Fire, Get)) return;
        // Overkill is already final hit damage. Only burning/DoT (including typed DoT multipliers) scales this burn.
        double dps = overkill * ReservationStat(player, aura, Stat.HeraldOfAshBurningPctOverkillDamagePerMinute) / 6000.0
            * Math.Max(0, 1 + (Get(Stat.BurnDamagePlusPct) + Get(Stat.DamageOverTimePlusPct)
                + Get(Stat.FireDamageOverTimePlusPct) + Get(Stat.DamageOverTimePlusPctWithHeraldSkills)) / 100.0)
            * Math.Max(0, 1 + (Get(Stat.DotMultiplierPlus) + Get(Stat.FireDotMultiplierPlus)) / 100.0)
            * Math.Max(0, 1 + ReservationStat(player, aura, Stat.HeraldOfAshBurningDamagePlusPctFinal) / 100.0)
            * Math.Max(0, 1 + skill.Stats.GetValueOrDefault(Stat.SupportBurningDamagePlusPctFinal) / 100.0)
            * DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal))
            * Game.SupportedDotMore(DamageType.Fire, Get, spell: false, includeCharges: false)
            * LoneMessengerHeraldDotMore(Get)
            * HeraldLifeReservationDamageMore(player, aura, playerStats);
        double radius = capturedRadius ?? ReservationRadius(player, aura, 10, skill, playerStats);
        double burnSeconds = ReservationDuration(player, aura, Stat.BaseSkillEffectDuration, 4000, skill);
        var loot = KillLootSupport.Read(skill.Stats);
        foreach (var (id, m) in player.Area.MonstersNear(at, radius))
            if (m is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, NonTargetable: false } && Dist(m.Walk.Position(now), at) <= radius
                && m.HeraldBurns.Add(now, dps, burnSeconds, loot, player))
            {
                player.Area.ActiveHeraldBurnMonsters.Add(id);
                m.LastHitBy = player;
                if (m.HeraldBurns.Buff is not null) continue;
                m.HeraldBurns.Buff = 1;
                ushort? burnVisual = aura.ArtVariation != 0 ? Art.BuffVisual("herald_of_ash_burning_buff", aura.ArtVariation) : null;
                player.Area.Buffs.Set(id, new(877, player.Id, Visual: burnVisual));
            }
    }

    public static async Task ReservationSkillsTick(Player player, double now)
    {
        List<AuraCatalog.Aura>? summons = null;
        bool catChanged = false, thunderHitOwner = false, thunderChangedLife = false, thunderChangedMana = false;
        int? thunderDeathEpoch = null;
        using (ProjectileMutationFast(player))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
            var state = player.Reservations;
            catChanged = CatAspectReconcileLocked(player, now);
            catChanged |= AvianReconcileLocked(player, now);
            catChanged |= CrabReconcileLocked(player, now);
            catChanged |= MadnessReconcileLocked(player, now);
            if (catChanged)
            {
                player.Pools = PoolsFor(player, player.Pools.Level);
                player.ApplyMovementSpeed();
            }
            if (state.Procs.Count > 0)
            {
                using var statScope = new PlayerStatScope(player);
                HeraldBurst? ice = null, ash = null;
                for (int count = Math.Min(256, state.Procs.Count); count > 0; count--)
                {
                    var proc = state.Procs.Dequeue();
                    if (!player.Auras.TryGetValue(proc.Skill, out var aura) || player.PlayerLife == 0) continue;
                    if (aura.EffectId == "HeraldOfPurity") (summons ??= []).Add(aura);
                    else if (aura.EffectId == "HeraldOfAsh")
                    {
                        var skill = (ash ??= new()).Prepare(player, aura);
                        ShowHeraldOfAshExplosionLocked(player, aura, proc.At, ash.ArtRadius);
                        ReservationAshLocked(player, aura, proc.At, proc.Target, now, skill, ash.Radius);
                    }
                    else if (aura.EffectId == "HeraldOfIce")
                    {
                        var skill = (ice ??= new()).Prepare(player, aura);
                        ShowHeraldOfIceExplosionLocked(player, aura, proc.At, skill, ice.ArtRadius);
                        ReservationDamageLocked(player, aura, proc.At, now, proc.Target, skill, ice);
                    }
                    else ReservationDamageLocked(player, aura, proc.At, now, proc.Target);
                }
            }
            if (ReservationAura(player, "HeraldOfThunder") is { } thunder && now < state.ThunderUntil && now >= state.NextThunder)
            {
                uint life = player.PlayerLife;
                uint mana = player.PlayerMana;
                thunderHitOwner = ReservationDamageLocked(player, thunder, player.Walk.Position(now), now);
                thunderChangedLife = player.PlayerLife != life;
                thunderChangedMana = player.PlayerMana != mana;
                if (thunderHitOwner && player.PlayerLife == 0) thunderDeathEpoch = player.IncomingHitEpoch;
                if (thunderHitOwner || thunderChangedLife || thunderChangedMana) player.Frames.Area?.Life.Changed(player);
            }
            if (ReservationAura(player, "TemporalRift") is not null && now >= state.NextEcho)
            {
                var at = player.Walk.Position(now);
                state.NextEcho = now + .1;
                state.Echoes.Enqueue(new(now, at.X, at.Y, player.PlayerLife, player.PlayerMana, player.EnergyShield.Current));
                while (state.Echoes.Count > 1 && state.Echoes.ElementAt(1).At <= now - 4) state.Echoes.Dequeue();
            }
            else if (ReservationAura(player, "TemporalRift") is null) state.Echoes.Clear();
            TickHeraldHiveLocked(player, now);
            ReservationArcticTrailLocked(player, now);
            LeaveBootGroundsLocked(player, now);
            TickItemShockedGroundsLocked(player, now);
            if (IsMonsterRunner(player))
            {
                TickBootGroundsLocked(player, now);
                TickPlayerShockedGroundsLocked(player, now);
            }
            TickNearbyBootScorchLocked(player, now);
            SpiderAspectTickLocked(player, now);
            ManiaReconcileLocked(player, now, player.Madness.Active);
            BarnaclesTickLocked(player, now);
            MadnessExplosionsLocked(player, now);
        }
        if (thunderDeathEpoch is int epoch)
            await PlayerDiedAtEpoch(player, "death from Herald of Thunder", epoch);
        else if ((thunderHitOwner || thunderChangedLife || thunderChangedMana)
            && player.Frames.Area is null && !player.Closed && !player.LeavingArea)
        {
            if (thunderChangedLife) await SendWorldRecord(player, player.Id, PlayerLifeUpdate(player), "life after Herald of Thunder");
            if (thunderHitOwner || thunderChangedMana) await SendPlayerMana(player, "resources after Herald of Thunder");
        }
        if (catChanged) await SendOwnAuraChanges(player);
        await TickCooldownTriggers(player, now);
        TickBanner(player, now);
        await TickInstantBuffSkills(player, now);
        await DrainTwisterGains(player);
        await DrainCatCryLosses(player);
        await PresentSiphoningCharges(player);
        if (summons is not null)
            foreach (var aura in summons) await SummonReservationFighter(player, aura, "Purity");
        await ReservationFightersTick(player, now);
        await TickStrongestDots(player, player.Area.ActiveHeraldBurnMonsters, m => m.HeraldBurns,
            (m, t) => MonsterDotTaken(m, DamageType.Fire, t), "burnt to death by Herald of Ash", DamageType.Fire,
                skill: "Herald of Ash");
        await PublishMinionOutcomes(player);
    }

    static void ReservationArcticTrailLocked(Player player, double now)
    {
        var state = player.Reservations;
        if (state.Trail.Count > 0)
        {
            for (int i = state.Trail.Count - 1; i >= 0; i--)
            {
                var patch = state.Trail[i];
                if (patch.Epoch is int epoch && epoch != player.ProjectileEpoch)
                    state.Trail.RemoveAt(i);
                else if (patch.Until <= now)
                {
                    state.Trail.RemoveAt(i);
                    if (patch.Object is uint obj)
                        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(obj), null, WorldId: obj, RemovesObject: true));
                }
            }
        }
        var arctic = ReservationAura(player, "ArcticArmour");
        bool stationary = arctic is not null && !player.Walk.Moving(now);
        if (!stationary && state.StationaryBuff != 0)
        {
            player.Area.Buffs.Clear(player.Id, 428, player.Id);
            state.StationaryBuff = 0;
        }
        else if (stationary && state.StationaryBuff == 0)
        {
            state.StationaryBuff = 1;
            player.Area.Buffs.Set(player.Id, new(428, player.Id));
        }
        if (arctic is not null && player.Walk.Moving(now) && now >= state.NextIce)
        {
            state.NextIce = now + .25;
            var at = player.Walk.Position(now);
            double duration = ReservationDuration(player, arctic, Stat.BaseSkillEffectDuration, 2500);
            const string art = "Metadata/Effects/Spells/ground_effects_v3/chilled/chilled_grd_arctic_armour.ao";
            var own = SupportedSkill(player, arctic.SkillId).Stats;
            if (own.GetValueOrDefault(Stat.SupportChillingAreasAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0)
                PlaceSkillChillingGroundLocked(player, at, 4, duration,
                    MergeSkillStats(CharacterPlayerStats(player), own), art);
            else AddChilledGroundLocked(player, at, now + duration, 4, art);
        }
        if (state.Trail.Count == 0) return;
        foreach (var m in player.Area.Monsters.Values)
        {
            if (m is not { Hostile: true, Dead: false, Life: > 0, NonTargetable: false }) continue;
            var position = m.Walk.Position(now);
            // An ally's ice chills as an ally's chill, unless the player's own ice reaches the monster too.
            bool own = false, reached = false;
            foreach (var t in state.Trail)
                if (Dist(t.At, position) <= t.Radius)
                {
                    reached = true;
                    if (!t.Ally)
                    {
                        own = true;
                        break;
                    }
                }
            if (reached)
                InflictedLocked(player, m, m.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, .3, now,
                    _ => 0, n => m.Effects[n], 1, stated: 10, default(MonsterElementalAilments.ShockRules),
                    attachment: null, ownAilment: own),
                    countAsInflicted: false, ownAilment: own);
        }
    }

    // Herald of Ice's shatter explosion: the worn skin's herald_of_ice_impact (MiscAnimatedArtVariations by
    // skill_art_variation), drawn at the explosion's radius where the shattered monster stood.
    static void ShowHeraldOfIceExplosionLocked(Player player, AuraCatalog.Aura aura, (int X, int Y) at, SupportedGem skill, double radius)
    {
        int variation = aura.ArtVariation;
        string? art = Art.Animated("herald_of_ice_impact", variation) ?? Art.Animated("herald_of_ice_impact", 0);
        if (ServerTrace.Skills)
            Console.WriteLine($"[gateway] {player.Connection.Remote} herald of ice explosion at ({at.X}, {at.Y}), radius {radius:0.#} (base {ReservationStat(player, aura, Stat.ActiveSkillBaseAreaOfEffectRadius)}, "
                + $"+{skill.Stats.GetValueOrDefault(Stat.ActiveSkillBaseRadiusPlus)}, area {skill.Stats.GetValueOrDefault(Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal)}% radius), "
                + $"skin variation {variation}: art {art ?? "none"}");
        if (art is null) return;
        ShowReservationArtLocked(player, at, art, AreaArtScale(radius, art), 2.0);
    }

    // Herald of Ash's on-kill explosion: the worn skin's herald_of_ash_impact (MiscAnimatedArtVariations by
    // skill_art_variation; the base one is HeraldOfAshExplosion, flameherald_explode.ao), drawn where the overkilled monster
    // died at the burning's radius. Without it the burn landed with nothing on screen (live 2026-11-29).
    static void ShowHeraldOfAshExplosionLocked(Player player, AuraCatalog.Aura aura, (int X, int Y) at, double radius)
    {
        int variation = aura.ArtVariation;
        string? art = Art.Animated("herald_of_ash_impact", variation) ?? Art.Animated("herald_of_ash_impact", 0);
        if (ServerTrace.Skills)
            Console.WriteLine($"[gateway] {player.Connection.Remote} herald of ash explosion at ({at.X}, {at.Y}), radius {radius:0.#}, "
                + $"skin variation {variation}: art {art ?? "none"}");
        if (art is null) return;
        ShowReservationArtLocked(player, at, art, AreaArtScale(radius, art), 2.0);
    }

    // Herald of Thunder's bolt (also the storms Storm Secret starts, which run the same storm): the worn skin's
    // herald_of_thunder_strike (MiscAnimatedArtVariations by skill_art_variation) on the struck monster. The art has no
    // art radius (MiscAnimated __col4 0): a single-target strike drawn at its own size.
    static void ShowHeraldOfThunderStrikeLocked(Player player, AuraCatalog.Aura aura, (int X, int Y) at, uint target)
    {
        int variation = SkillArtVariation(player, GemSkillEffects(player).FirstOrDefault(g => g.Id == aura.SkillId).Gem);
        string? art = Art.Animated("herald_of_thunder_strike", variation) ?? Art.Animated("herald_of_thunder_strike", 0);
        if (ServerTrace.Skills)
            Console.WriteLine($"[gateway] {player.Connection.Remote} herald of thunder bolt on 0x{target:x} at ({at.X}, {at.Y}), "
                + $"skin variation {variation}: art {art ?? "none"}");
        if (art is null) return;
        ShowReservationArtLocked(player, at, art, 1f, 1.5);
    }

    // A short-lived server-drawn effect at a point, removed after its lifetime unless the area changed.
    static void ShowReservationArtLocked(Player player, (int X, int Y) at, string art, float scale, double seconds)
    {
        var area = player.Area;
        var instance = player.Instance;
        int epoch = player.ProjectileEpoch;
        uint obj = player.TakeObjectId();
        player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(obj, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(at.X, at.Y, art) { Flags0 = EffectObject.FixedRotation, Scale = scale }.Blob()),
            $"0x02bb create effect 0x{obj:x} {art} at ({at.X}, {at.Y}), scale {scale:0.###}", WorldId: obj, CreatesObject: true));
        player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(obj), null, WorldId: obj));
        RemoveSharedEffectAfter(player, area, instance, epoch, obj, seconds);
    }

    static void AddChilledGroundLocked(Player player, (int X, int Y) at, double until, int radius, string artPath,
        bool ally = false)
    {
        if (radius <= 0) return;
        uint obj = player.TakeObjectId();
        var art = new EffectObject(at.X, at.Y, artPath)
        { Flags0 = EffectObject.FixedRotation, Scale = radius / 23f };
        player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(obj, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            art.Blob()), null, WorldId: obj, CreatesObject: true));
        player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(obj), null, WorldId: obj));
        player.Reservations.Trail.Add(new(at, until, obj, radius, player.ProjectileEpoch) { Ally = ally });
    }

    static byte[] RecallTemporalRiftLocked(Player player)
    {
        var history = player.Reservations.Echoes;
        if (!history.TryPeek(out var old) || player.PlayerLife == 0 || !player.Layout.WalkableFor(old.X, old.Y, 0)) return [];
        player.Walk.Teleport(old.X, old.Y, AreaTime(player));
        player.PlayerLife = Math.Min(old.Life, player.PlayerUnreservedLife);
        player.PlayerMana = Math.Min(old.Mana, (uint)UnreservedMana(player));
        player.EnergyShield.Empty();
        player.EnergyShield.Recover((uint)Math.Clamp(old.Shield, 0, uint.MaxValue));
        history.Clear();
        return InstanceProtocol.Teleport(player.Id, old.X, old.Y, worldZ: InstanceProtocol.FollowTerrainZ);
    }
}
