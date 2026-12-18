using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public static bool IsColdSnap(string? effect) =>
        effect is "ColdSnap" or "ColdSnapAltX" or "ColdSnapAltY" or "ColdSnapRoyale" or "VaalColdSnap";

    static bool IsVortexGround(string? effect) => effect is "Vortex" or "VortexRoyale";

    public static bool IsVortex(string? effect) =>
        effect is "Vortex" or "VortexAltX" or "VortexRoyale";

    public static bool IsCreepingFrost(string? effect) =>
        effect is "CreepingFrost" or "CreepingFrostAltX" or "CreepingFrostAltY" or "CreepingFrostRoyale";

    static readonly uint[] ColdGroundMore =
    [
        Stat.SupportAreaConcentrateAreaDamagePlusPctFinal, Stat.SupportControlledDestructionSpellDamagePlusPctFinal,
        Stat.SupportEfficacySpellDamagePlusPctFinal, Stat.SupportEfficacyDamageOverTimePlusPctFinal,
        Stat.SupportRapidDecayDamageOverTimePlusPctFinal, Stat.SupportHypothermiaColdDamageOverTimePlusPctFinal,
        Stat.SupportBonechillColdDamagePlusPctFinal, Stat.UniqueRingSupportEffectDamagePlusPctFinal,
        Stat.CrueltyDamageOverTimePlusPctFinal, Stat.SupportTrapAndMineDamagePlusPctFinal,
        Stat.SupportTrapDamagePlusPctFinal, Stat.SupportRemoteMine2DamagePlusPctFinal, Stat.SupportDivineCryDamagePlusPctFinal,
        Stat.SupportCrabTotemDamagePlusPctFinal, Stat.SupportReducedDurationDamagePlusPctFinal,
        Stat.SupportGemElementalDamagePlusPctFinal,
    ];

    static bool ChillingAreaIncreasesColdTaken(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.KeystoneColdPurist) != 0
        || stats.GetValueOrDefault(Stat.SupportChillingAreasAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0;

    const string SkillChilledGroundArt = "Metadata/Effects/Spells/ground_effects_v3/chilled/chilled_grd.ao";

    public static void PlaceSkillChillingGroundLocked(Player player, (int X, int Y) at, int radius, double duration,
        IReadOnlyDictionary<uint, int> stats, string art = SkillChilledGroundArt, bool proxy = false,
        ProjectileSession? session = null)
    {
        if (duration <= 0 || radius <= 0) return;
        ShowReservationArtLocked(player, at, art, radius / 23f, duration);
        (session ?? ProjectilesFor(player)).AddChillingGround(at, radius, duration, stats, proxy: proxy);
    }

    static double ColdGroundDps(Func<uint, int> get, Func<uint, int> own, bool spell, bool mine, bool trap, bool totem = false,
        bool liveSupports = false)
    {
        if (DamageStats.ProhibitedOverTime(DamageType.Cold, get)) return 0;
        double increased = DamageStats.GlobalDamageIncrease(get) + get(Stat.ColdDamagePlusPct)
            + get(Stat.ElementalDamagePlusPct) + get(Stat.AreaDamagePlusPct)
            + get(Stat.DamageOverTimePlusPct) + get(Stat.ColdDamageOverTimePlusPct);
        double more = ColdGroundMore.Aggregate(1d, (value, stat) => value * Math.Max(0, 1 + own(stat) / 100d));
        if (spell && own(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
        {
            increased += DamageStats.SpellIncrease(get);
            more *= PlayerHitDamage.SpellDamageMore(get, DamageTypeHistory.Cold);
            if (get(Stat.HasArcaneSurge) != 0)
                more *= Math.Max(0, 1 + own(Stat.SupportArcaneSurgeSpellDamagePlusPctFinalWhileYouHaveArcaneSurge) / 100d);
        }
        if (!liveSupports && own(Stat.ElementalDamagePlusPctFinalPerRighteousCharge) is > 0 and var perInspiration
            && get(Stat.CurrentRighteousCharges) is > 0 and var inspirationCharges)
            more *= 1 + (double)perInspiration * inspirationCharges / 100d;
        if (mine || trap)
            increased += (double)get(mine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct) + get(Stat.TrapOrMineDamagePlusPct);
        if (totem) increased += get(Stat.TotemDamagePlusPct);
        if (mine || trap)
            more *= Math.Max(0, 1 + get(Stat.SkitterbotsTrapMineDamagePlusPctFinal) / 100d);
        if (trap)
            more *= DamageFactor(own(Stat.SupportMultithrowDamagePlusPctFinal))
                * DamageFactor(own(Stat.SupportClustertrapDamagePlusPctFinal));
        double multiplier = Math.Max(0, 1 + ((double)get(Stat.DotMultiplierPlus) + get(Stat.ColdDotMultiplierPlus)) / 100d);
        return Math.Max(0, own(Stat.BaseColdDamageToDealPerMinute) / 60d) * Math.Max(0, 1 + increased / 100) * more * multiplier
            * Game.SupportedDotMore(DamageType.Cold, get, lifetap: !liveSupports)
            * DamageStats.ElementalMore(get(Stat.OccultistColdDamagePlusPctFinal))
            * DamageStats.ElementalMore(get(Stat.CombinedElementalDamagePlusPctFinal));
    }

    public sealed partial class ProjectileSession
    {
        // Cold Snap grounds of this player with their Frenzy Charge rules (chance on a kill in the area; Vaal: one a
        // second while an enemy is in it).
        sealed class ColdSnapGround(DamageGround ground)
        {
            public readonly DamageGround Ground = ground;
            public double NextFrenzy;
        }
        readonly List<ColdSnapGround> coldSnapGrounds = [];

        bool LiveColdSnap(ColdSnapGround snap) => Active && damageGroundArea is { } area
            && DamageGroundsByArea.TryGetValue(area, out var state) && state.Grounds.Contains(snap.Ground);

        internal readonly record struct ColdSnapCredit(Player Owner, GameArea Area, int Epoch, int Chance);

        static readonly RuleTable<SpawnedMonster, ColdSnapCredit[]> ColdSnapAtDeath = new();

        internal static void RecordColdSnapDeath(Player host, SpawnedMonster monster, double now)
        {
            // An empty snapshot also matters: new ground over a corpse must not earn credit.
            ColdSnapAtDeath.AddOrUpdate(monster, CaptureColdSnapDeaths(host, monster.Walk.Position(now), now));
        }

        internal static ColdSnapCredit[] TakeColdSnapDeath(Player host, SpawnedMonster monster, (int X, int Y) at, double now)
        {
            if (!ColdSnapAtDeath.TryGetValue(monster, out var credits))
                return monster.SoulKillProcessed ? [] : CaptureColdSnapDeaths(host, at, now);
            ColdSnapAtDeath.Remove(monster);
            return credits;
        }

        internal static ColdSnapCredit[] CaptureColdSnapDeaths(Player host, (int X, int Y) at, double now)
        {
            using var mutation = ProjectileMutation(host, advance: false);
            var area = host.Area;
            if (!DamageGroundsByArea.TryGetValue(area, out var state) || state.Grounds.Count == 0) return [];
            var point = Vector(at);
            long when = ProjectileRuntime.Time(now);
            return state.Grounds.Where(ground => ground.ColdSnapKillChance > 0
                && ground.Start <= when && when < ground.End && ActiveDamageGround(ground)
                && GroundCoversPoint(ground, point, GroundRadiusAt(ground, when)))
                .GroupBy(ground => ground.Source.Player)
                .Select(group => new ColdSnapCredit(group.Key, area, group.Key.ProjectileEpoch,
                    group.Max(ground => ground.ColdSnapKillChance))).ToArray();
        }

        internal static void ColdSnapFrenzyOnGroundDeath(ColdSnapCredit[] credits)
        {
            foreach (var (player, area, epoch, chance) in credits)
            {
                if (player is not { Closed: false, LeavingArea: false, PlayerLife: > 0 }
                    || player.ProjectileEpoch != epoch || !ReferenceEquals(player.Area, area)) continue;
                var charge = PlayerStat(player, Stat.ColdSnapUsesAndGainsPowerChargesInsteadOfFrenzy) != 0
                    ? ChargeType.Power : ChargeType.Frenzy;
                if (RandomRolls.Chance(chance, 100, AreaRng(player)))
                    ChargesOf(player).Enqueue(new ChargeEvent.Grant(charge, 1, "Cold Snap ground death"));
            }
        }

        void ColdSnapEachSecond(GameArea area, DamageGround ground, double at)
        {
            if (Player.Closed || Player.LeavingArea || Player.Paused || Player.PlayerLife == 0 || InTown(Player)) return;
            var snap = coldSnapGrounds.FirstOrDefault(s => ReferenceEquals(s.Ground, ground));
            if (snap is null || at < snap.NextFrenzy) return;
            var centre = ground.CurrentCentre;
            double radius = GroundRadiusAt(ground, ProjectileRuntime.Time(at));
            if (!area.MonstersNear((centre.X, centre.Y), radius).Any(p => DamageGroundTarget(p.Value)
                    && GroundCoversPoint(ground, Vector(p.Value.Walk.Position(at)), radius))) return;
            snap.NextFrenzy = at + 1;
            ChargesOf(Player).Enqueue(new ChargeEvent.Grant(ChargeType.Frenzy, 1, "Vaal Cold Snap"));
            if (GameServer.Core.Diagnostics.ServerTrace.Skills)
                Console.WriteLine($"[gateway] Vaal Cold Snap Frenzy Charge: enemy in its area (t={at:0.00})");
        }

        sealed record GroundMovement(int Effect, double CellsPerSecond, int Limit, bool FollowsOwner = false)
        {
            // A proxy's Vaal Cold Snap area is fixed at the proxy's position but still ticks the owner's Frenzy aura.
            public bool StaticOwnerArea { get; init; }
        }

        void CreepingFrostAtEnd(ProjectileEvent value)
        {
            if (value.Projectile.Use.Payload is not ProjectileOffense shot || !IsCreepingFrost(SkillsFor(Player).EffectId(shot.Effect))
                || value.Reason is not (ProjectileEndReason.Enemy or ProjectileEndReason.Terrain
                    or ProjectileEndReason.Distance or ProjectileEndReason.Lifetime)) return;
            var caster = shot.ActualCaster ?? CharacterPlayerStats(Player);
            CreepingGroundAtEnd(value, shot.Effect, shot.SkillStats, caster, shot.FromMine, shot.FromTrapOrMine,
                shot.FromTotem, shot.GhorrDotMore * (shot.FromTotem || shot.FromTrapOrMine ? shot.DotProfileMore : 1),
                playerCaster: true, proxy: shot.FromTotem || shot.FromTrapOrMine || shot.Mirage || shot.ActualCaster is not null);
        }

        public void CreepingGroundAtEnd(ProjectileEvent value, int effect, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int> caster, bool mine = false, bool trapOrMine = true, bool totem = false,
            double more = 1, bool playerCaster = false, bool proxy = true)
        {
            if (value.Reason is not (ProjectileEndReason.Enemy or ProjectileEndReason.Terrain
                or ProjectileEndReason.Distance or ProjectileEndReason.Lifetime or ProjectileEndReason.Landing)) return;
            var stats = SkillAreaStats(Player, own, effect, caster);
            int Get(uint stat) => stats.GetValueOrDefault(stat);
            int Own(uint stat) => own.GetValueOrDefault(stat);
            int Source(uint stat) => caster.GetValueOrDefault(stat);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Source,
                stat => stat == Stat.SkillEffectDurationPlusPct ? Own(stat) + Get(Stat.ArcticBreathDurationPlusPct) : Own(stat));
            int secondary = Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius);
            int radius = SkillArea.Radius(secondary > 4 ? secondary : 18 + secondary, Get, spell: true);
            double baseDps = ColdGroundDps(Get, Own, spell: true, mine, trap: trapOrMine && !mine, totem: totem);
            double dps = new SkillDamageContext(SkillHitKind.Spell, caster)
                .OverTime(new(DamageType.Cold, baseDps * more, duration)).DamagePerSecond;
            // Local starting speed for the chilling ground. The Floes gem's native movement modifier applies to it.
            double increase = (long)Get(Stat.ArcticBreathChillingAreaMovementVelocityPlusPct)
                + Get(Stat.ChillingAreaMovementVelocityPlusPct);
            double pace = 10 * Math.Max(0, 1 + increase / 100);
            int limit = Own(Stat.ArcticBreathMaximumNumberOfSkullsAllowed);
            PlaceCreepingGround(value.Position, radius, duration, dps, stats, new(effect, pace, limit), KillLootSupport.Read(own),
                proxy: proxy);
        }

        public void PlaceVortexGround((int X, int Y) at, int effect, IReadOnlyDictionary<uint, int> own,
            double damageMore, PlacedSkills.Placed? placed = null, IReadOnlyDictionary<uint, int>? casterOverride = null,
            bool companionTrap = false)
        {
            var caster = casterOverride ?? (placed is not null ? TotemCasterStats(CharacterPlayerStats(Player)) : CharacterPlayerStats(Player));
            var area = companionTrap ? NonPlayerSkillAreaStats(Player, own, effect, caster)
                : SkillAreaStats(Player, own, effect, caster);
            int Own(uint key) => own.GetValueOrDefault(key);
            int Get(uint key) => area.GetValueOrDefault(key);
            double duration = placed?.EffectDurationSeconds
                ?? SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), caster.GetValueOrDefault, Own);
            double dps = ColdGroundDps(Get, Own, spell: true, mine: placed is { Mine: true },
                trap: companionTrap || placed is { Mine: false });
            dps = new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(new(DamageType.Cold, dps, duration)).DamagePerSecond;
            int radius = SkillArea.Radius(Math.Max(1, Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius)), Get, spell: true);
            PlaceTypedDamageGround(Vector(at), radius, duration, DamageType.Cold, dps * damageMore, Runtime.Now,
                chillStats: area, loot: KillLootSupport.Read(own), proxy: placed is not null, coldKind: ColdGroundKind.Vortex);
        }

        internal void PlaceKatabasisGround((int X, int Y) at, int effect, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int> caster, double damageMore)
        {
            var area = SkillAreaStats(Player, own, effect, caster);
            int Own(uint key) => own.GetValueOrDefault(key);
            int Get(uint key) => area.GetValueOrDefault(key);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), caster.GetValueOrDefault, Own);
            if (duration <= 0) return;
            double dps = new SkillDamageContext(SkillHitKind.Attack, caster).OverTime(
                new(DamageType.Cold, ColdGroundDps(Get, Own, spell: false, mine: false, trap: false), duration)).DamagePerSecond;
            int baseRadius = Own(Stat.ActiveSkillBaseAreaOfEffectRadius) is > 0 and var br ? br : 16;
            int radius = Own(Stat.DisplayFixedArea) != 0 ? baseRadius : SkillArea.Radius(baseRadius, Get, spell: false);
            int fullLifeDamage = Own(Stat.SupportDamageWhileOnFullLifePlusPctFinal);
            if (fullLifeDamage != 0 && AttackSupportOnFullLife(Player))
                dps *= DamageFactor(fullLifeDamage);
            PlaceTypedDamageGround(Vector(at), radius, duration, DamageType.Cold, dps * damageMore, Runtime.Now,
                chillStats: area, loot: KillLootSupport.Read(own), coldKind: ColdGroundKind.Katabasis);
        }

        internal void PlaceVortexTotemGround(TotemState.Totem totem, int effect, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int> caster, (int X, int Y) centre, double damageMore)
        {
            var area = SkillAreaStats(Player, own, effect, caster);
            int Own(uint key) => own.GetValueOrDefault(key);
            int Get(uint key) => area.GetValueOrDefault(key);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
                key => caster.GetValueOrDefault(key), Own);
            double dps = new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(
                new(DamageType.Cold, ColdGroundDps(Get, Own, spell: true, mine: false, trap: false, totem: true), duration)).DamagePerSecond
                * damageMore;
            int radius = SkillArea.Radius(Math.Max(1, Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius)), Get, spell: true);
            PlaceTypedDamageGround(Vector(centre), radius, duration, DamageType.Cold, dps, Runtime.Now,
                chillStats: area, loot: KillLootSupport.Read(own), proxy: true, totem: totem,
                coldKind: ColdGroundKind.Vortex);
        }

        internal void ReleaseVortexProjection((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) origin, (int X, int Y) aim, IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster,
            SkillCriticalRoll? critical, SacrificeUse sacrifice, Func<bool> current, ushort sequence, int repeat,
            double damageMore, SpawnedMonster? brandedTarget, double dotMore, bool extraUnnerveOnHit = false)
        {
            var area = SkillAreaStats(Player, own, gem.Effect, caster);
            int Get(uint key) => area.GetValueOrDefault(key);
            int Own(uint key) => own.GetValueOrDefault(key);
            int Caster(uint key) => caster.GetValueOrDefault(key);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Caster, Own);
            double dps = new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(
                new(DamageType.Cold, ColdGroundDps(Get, Own, spell: true, mine: false, trap: false), duration)).DamagePerSecond;
            int radius = SkillRadius(Player, own, spell: true, gem.Effect);
            int groundRadius = SkillArea.Radius(Math.Max(1, Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius)), Get, spell: true);
            var fallbackCentre = SpellCentre(Player, gem.Effect, origin, aim);
            int maximum = Own(Stat.FrostBoltNovaNumberOfFrostBoltsToDetonate);
            var bolts = maximum <= 0 ? [] : Runtime.Projectiles.Where(p => p.Use.Owner.Id == Player.Id
                    && p.Use.Payload is ProjectileOffense { ActualCaster: null, FromTotem: false, FromTrapOrMine: false } shot
                    && SkillsFor(Player).EffectId(shot.Effect) is "FrostBolt" or "FrostBoltAltX" or "FrostBoltAltY" or "FrostBoltRoyale")
                .Select(p => (p.Id, At: ((int)Math.Round(p.Position.X), (int)Math.Round(p.Position.Y))))
                .Where(p => Dist(aim, p.At) <= Math.Max(60, radius + 30))
                .OrderBy(p => Dist(aim, p.At)).ThenBy(p => p.Id).Take(maximum).ToArray();
            if (bolts.Length == 0) { At(fallbackCentre, radius, groundRadius, 1); return; }
            double areaMore = Math.Max(0, 1 + Own(Stat.ActiveSkillAreaOfEffectPlusPctFinalWhenCastOnFrostbolt) / 100d);
            int frostboltArea = Own(Stat.VortexAreaOfEffectPlusPctWhenCastOnFrostbolt);
            int hitRadius = frostboltArea != 0
                ? SkillArea.Radius(SkillArea.BaseRadius(SkillsFor(Player).EffectId(gem.Effect), Get),
                    key => Get(key) + (key == SkillArea.BaseIncreased ? frostboltArea : 0), spell: true, areaMore)
                : (int)Math.Floor(radius * SkillArea.RadiusMultiplier(Own(Stat.ActiveSkillAreaOfEffectPlusPctFinalWhenCastOnFrostbolt)));
            int dotRadius = frostboltArea != 0
                ? SkillArea.Radius(Math.Max(1, Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius)),
                    key => Get(key) + (key == SkillArea.BaseIncreased ? frostboltArea : 0), spell: true, areaMore)
                : (int)Math.Floor(groundRadius * SkillArea.RadiusMultiplier(Own(Stat.ActiveSkillAreaOfEffectPlusPctFinalWhenCastOnFrostbolt)));
            double boltMore = Math.Max(0, 1 + Own(Stat.ActiveSkillIfUsedThroughFrostboltDamagePlusPctFinal) / 100d);
            bool detonated = false;
            foreach (var bolt in bolts)
                if (Runtime.Consume(bolt.Id)) { detonated = true; At(bolt.At, hitRadius, dotRadius, boltMore); }
            if (!detonated) At(fallbackCentre, radius, groundRadius, 1);

            void At((int X, int Y) centre, int effectiveHitRadius, int effectiveDotRadius, double more)
            {
                Enqueue(() => AreaSkillHitForUse(null, Player, gem.Id, gem, centre, centre, immediate: true, sequence: sequence,
                    repeat: repeat, damageMore: damageMore * more, radiusOverride: effectiveHitRadius, criticalRoll: critical,
                    sacrifice: sacrifice, triggeredCurrent: current, brandedTarget: brandedTarget,
                    extraUnnerveOnHit: extraUnnerveOnHit));
                PlaceTypedDamageGround(Vector(centre), effectiveDotRadius, duration, DamageType.Cold, dps * damageMore * more * dotMore,
                    Runtime.Now, chillStats: area, loot: KillLootSupport.Read(own), coldKind: ColdGroundKind.Vortex);
            }
        }

        // Cold Snap's second part: chilled ground at the burst that deals cold damage over time. Gameplay coverage grows
        // linearly from the secondary radius to the tertiary one (Cold Snap 15 -> 30, Vaal 20 -> 36 at base) over its
        // duration; its art (grd_fx.ao: no default animation, no growth) stays drawn at the final scale.
        internal void PlaceColdSnapGround((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) at, SupportedGem source, double damageMore) =>
            PlaceColdSnapGroundCore(gem.Effect, gem.Gem, at, source.Stats, CharacterPlayerStats(Player), damageMore,
                mine: false, trap: false, durationOverride: null);

        internal void PlaceColdSnapPlacedGround(PlacedSkills.Placed placed, uint gemHash,
            IReadOnlyDictionary<uint, int> caster, double damageMore) =>
            PlaceColdSnapGroundCore(placed.Effect, gemHash, placed.At, placed.Own, caster, damageMore,
                mine: placed.Mine, trap: !placed.Mine, durationOverride: placed.EffectDurationSeconds, proxy: true);

        internal void PlaceColdSnapTotemGround((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) at, SupportedGem source, IReadOnlyDictionary<uint, int> caster, double damageMore) =>
            PlaceColdSnapGroundCore(gem.Effect, gem.Gem, at, source.Stats, caster, damageMore,
                mine: false, trap: false, durationOverride: null, totem: true, proxy: true);

        void PlaceColdSnapGroundCore(int effectRow, uint gemHash, (int X, int Y) at,
            IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster, double damageMore,
            bool mine, bool trap, double? durationOverride, bool totem = false, bool proxy = false)
        {
            if (!Active) return;
            var area = SkillAreaStats(Player, own, effectRow, caster);
            int Get(uint key) => area.GetValueOrDefault(key);
            int Own(uint key) => own.GetValueOrDefault(key);
            int Caster(uint key) => caster.GetValueOrDefault(key);
            bool vaal = SkillsFor(Player).EffectId(effectRow) == "VaalColdSnap";
            var durationKind = vaal ? SkillDurationModifiers.Kinds.Vaal : SkillDurationModifiers.Kinds.None;
            double duration = durationOverride ?? SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Caster, Own, durationKind);
            double dps = new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(
                new(DamageType.Cold, ColdGroundDps(Get, Own, spell: true, mine, trap, totem), duration)).DamagePerSecond
                * damageMore;
            int start = SkillArea.Radius(Math.Max(1, Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius)), Get, spell: true);
            int end = Math.Max(start, SkillArea.Radius(Math.Max(1, Own(Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius)), Get, spell: true));
            if (duration <= 0 || start <= 0 || Own(Stat.BaseColdDamageToDealPerMinute) <= 0) return;
            // The worn skin's ground (SkillArtVariations cold_snap: Default, BigHands, Azurite, ProtoVaal, Overseer,
            // Blighted, Delirium), MiscAnimatedArtVariations by skill_art_variation; the default skin's when it has none.
            string artId = vaal ? "vaal_cold_snap_ground_effect" : "cold_snap_ground_effect";
            int variation = gemHash == 0 ? 0 : SkillArtVariation(Player, gemHash);
            string art = Art.Animated(artId, variation) ?? Art.Animated(artId, 0)
                ?? (vaal ? "Metadata/Effects/Spells/vaal_skills/cold_snap/aura/fadein.ao" : "Metadata/Effects/Spells/cold_snap_02/grd_fx.ao");
            uint id = Player.TakeObjectId();
            var visual = new Visual(id, default);
            Player.TrackProjectileObject(id);
            float scale = AreaArtScale(end, art);
            var effect = new EffectObject(at.X, at.Y, art) { Flags0 = EffectObject.FixedRotation, Scale = scale };
            Create(id, () =>
            {
                if (visual.Ended) return null;
                visual.Created = true;
                return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
            }, wake: true);
            var placed = AddDamageGround(Vector(at), end, duration, DamageType.Cold, dps, Runtime.Now, visual, area,
                vaal ? new GroundMovement(effectRow, 0, 0, FollowsOwner: !proxy) { StaticOwnerArea = proxy } : null, loot: KillLootSupport.Read(own),
                startRadius: start, proxy: mine || trap || totem || proxy,
                coldSnapKillChance: Own(Stat.ChanceToGainFrenzyChargeOnKillingEnemyAffectedByColdSnapGroundPct),
                coldKind: vaal ? ColdGroundKind.VaalColdSnap : ColdGroundKind.ColdSnap);
            coldSnapGrounds.RemoveAll(snap => !LiveColdSnap(snap));
            if (Own(Stat.VaalColdSnapGainFrenzyChargeEverySecondIfEnemyInAura) != 0)
                coldSnapGrounds.Add(new(placed));
            if (GameServer.Core.Diagnostics.ServerTrace.Skills)
                Console.WriteLine($"[gateway] Cold Snap ground 0x{id:x} ({(vaal ? "Vaal" : "normal")}) at ({at.X},{at.Y}) " +
                $"radius {end} (live {start}->{end}){(vaal ? ", follows the caster" : "")} over {duration:0.00}s, {dps:0} cold dps, skin {variation}: {art} scale {scale:0.00}");
        }

        void PlaceCreepingGround(ProjectileVector centre, int radius, double duration, double dps,
            IReadOnlyDictionary<uint, int> chill, GroundMovement movement, KillLootSupport loot, bool proxy = false)
        {
            if (duration <= 0 || radius <= 0) return;
            uint id = Player.TakeObjectId();
            var visual = new Visual(id, default);
            Player.TrackProjectileObject(id);
            var effect = new EffectObject((int)Math.Round(centre.X), (int)Math.Round(centre.Y),
                "Metadata/Effects/Spells/arctic_breath_02/aura/arctic_aura.ao")
                { Flags0 = EffectObject.FixedRotation, Scale = radius / 23f };
            Create(id, () =>
            {
                if (visual.Ended) return null;
                visual.Created = true;
                return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
            }, wake: true);
            AddDamageGround(centre, radius, duration, DamageType.Cold, dps, Runtime.Now, visual, chill, movement, loot: loot,
                proxy: proxy, coldKind: ColdGroundKind.CreepingFrost);
        }

        static void MoveColdGround(GameArea area, DamageGround ground, double at, double seconds)
        {
            if (ground.Movement is { } ownerArea && (ownerArea.FollowsOwner || ownerArea.StaticOwnerArea))
            {
                if (ownerArea.FollowsOwner)
                {
                    // Vaal Cold Snap's area is around the caster: move it before testing for nearby enemies.
                    var owner = Vector(ground.Source.Player.Walk.Position(at));
                    var from = ground.CurrentCentre;
                    if ((owner - from).Length >= .5)
                    {
                        ground.CurrentCentre = owner;
                        int ox = (int)Math.Round(owner.X), oy = (int)Math.Round(owner.Y);
                        if (ground.Visual is { } follow && (ox != (int)Math.Round(from.X) || oy != (int)Math.Round(from.Y)))
                            ground.Source.World(follow.Id, InstanceProtocol.MoveTo(follow.Id, ox, oy, (float)seconds, InstanceProtocol.FollowTerrain));
                    }
                }
                ground.Source.ColdSnapEachSecond(area, ground, at);
                return;
            }
            if (ground.Movement is not { CellsPerSecond: > 0 } move) return;
            var centre = ground.CurrentCentre;
            const double search = 45;
            var aim = area.MonstersNear((centre.X, centre.Y), search).Where(p => DamageGroundTarget(p.Value)
                    && p.Value is { OwnerId: null, Asleep: false })
                .Select(p => (Point: Vector(p.Value.Walk.Position(at)), p.Key))
                .Where(p => (p.Point - centre).Length <= search)
                .OrderBy(p => (p.Point - centre).Length).ThenBy(p => p.Key).FirstOrDefault();
            if (aim.Key == 0) return;
            var ray = aim.Point - centre;
            if (ray.Length < .01) return;
            var next = centre + ray.Unit * Math.Min(ray.Length, move.CellsPerSecond * seconds);
            int x = (int)Math.Round(next.X), y = (int)Math.Round(next.Y);
            var player = ground.Source.Player;
            if (!player.Layout.WalkableFor(x, y, 0) || player.Barrier.Contains((x, y))) return;
            ground.CurrentCentre = next;
            if (ground.Visual is { } visual && (x != (int)Math.Round(centre.X) || y != (int)Math.Round(centre.Y)))
                ground.Source.World(visual.Id, InstanceProtocol.MoveTo(visual.Id, x, y, (float)seconds, InstanceProtocol.FollowTerrain));
        }
    }
}
