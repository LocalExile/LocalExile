using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string ShaperMemoryEffect = "SummonShaperApparition";
    const string ShaperMemoryBody = "Metadata/Monsters/AtlasBosses/TheShaperBossStandaloneMirage";
    const int Devastation = 12581, Ire = 12582, Despair = 12583;
    const ushort RemembranceBuff = 2601, ShaperMemoryNoChargeBuff = 2638, ShaperMemorySkill = 0x4000;
    const int ShaperMemorySlamRadius = 23, ShaperMemoryBeamHalfWidth = 4;

    sealed class ShaperMemoryState(WornGrantedSkills.Grant grant)
    {
        public readonly WornGrantedSkills.Grant Grant = grant;
        public long EnergyShieldSpent;
        public ushort DisplayedCharges;
        public bool Pending;
        public uint Actor;
        public SpawnedMonster? Body;
        public Action<bool>? RemoveActor;
    }
    static readonly RuleTable<Player, ShaperMemoryState> ShaperMemories = new();

    static int ReadShaperMemoryVariant(IReadOnlyDictionary<uint, int> stats) =>
        GolemStat(stats, Stat.ShaperApparitionAbility);

    static WornGrantedSkills.Grant? CurrentShaperMemoryGrant(Player player) =>
        AllWornGrantedSkillsOf(player).FirstOrDefault(grant => grant.EffectId == ShaperMemoryEffect) is { Host: > 0 } worn
            ? worn : null;

    static void RecordShaperMemoryEnergyShieldLocked(Player player, uint spent, IReadOnlyDictionary<uint, int> stats)
    {
        int perCharge = GolemStat(stats, Stat.GainCelestialChargePerXSpentEs);
        int maximum = GolemStat(stats, Stat.MaximumCelestialCharges);
        if (perCharge <= 0 || maximum <= 0 || CurrentShaperMemoryGrant(player) is not { } grant) return;
        if (!ShaperMemories.TryGetValue(player, out var state) || state.Grant != grant)
        {
            if (state is not null) RetireShaperMemoryLocked(player, state);
            ShaperMemories.AddOrUpdate(player, state = new(grant));
        }
        if (state.Pending || state.Actor != 0) return;
        state.EnergyShieldSpent = Math.Min((long)perCharge * maximum, state.EnergyShieldSpent + spent);
        ShowRemembranceLocked(player, state, state.EnergyShieldSpent / perCharge);
    }

    static void ShowRemembranceLocked(Player player, ShaperMemoryState state, long charges)
    {
        ushort count = (ushort)Math.Min(ushort.MaxValue, charges);
        if (state.DisplayedCharges == count) return;
        state.DisplayedCharges = count;
        if (count == 0) player.Area.Buffs.Clear(player.Id, RemembranceBuff, player.Id);
        else player.Area.Buffs.Set(player.Id, new(RemembranceBuff, player.Id, Stacks: count));
    }

    static void RetireShaperMemoryLocked(Player player, ShaperMemoryState state)
    {
        state.RemoveActor?.Invoke(false);
        ShowRemembranceLocked(player, state, 0);
        ShaperMemories.Remove(player);
    }

    static async Task<bool> CastShaperMemory(Player player, ushort source, (int X, int Y) aim, Func<bool> current)
    {
        var gem = SupportedSkill(player, source);
        var stats = PlayerStatValues(player);
        int perCharge = GolemStat(stats, Stat.GainCelestialChargePerXSpentEs);
        int maximum = GolemStat(stats, Stat.MaximumCelestialCharges);
        if (!gem.RequirementsMet || gem.WornGrant is not { } grant || !ShaperMemories.TryGetValue(player, out var state) || state.Grant != grant
            || state.Actor != 0 || state.Pending || perCharge <= 0 || maximum <= 0 || state.EnergyShieldSpent < (long)perCharge * maximum
            || Monsters.Find(ShaperMemoryBody) is not { Supported: true } variety) return false;
        var catalog = SkillsFor(player);
        int effect = ReadShaperMemoryVariant(stats) switch { 1 => Devastation, 2 => Ire, 3 => Despair, _ => -1 };
        if (effect < 0) return false;
        int level = gem.Level;
        var local = catalog.EffectStats(effect, level).ToDictionary(p => p.Item1, p => p.Item2);
        var equipment = ItemsOf(player).EquipmentSnapshot();
        var variant = WornSupportedSkill(player, grant, equipment, null, supportTarget: effect);
        ApplySupportStats(player, local, variant.Supports);
        if (catalog.FindByRow(ShaperMemorySkill, effect, level, [.. local.Select(p => (p.Key, p.Value))]) is not { } skill) return false;
        int epoch = player.ProjectileEpoch;
        bool SourceCurrent() => CurrentGameWork && player.ProjectileActive(epoch) && player.PlayerLife > 0
            && ShaperMemories.TryGetValue(player, out var active) && ReferenceEquals(active, state)
            && SupportedSkill(player, source) is { RequirementsMet: true, WornGrant: { } worn } && worn == grant;
        state.Pending = true;
        try
        {
            double release = AreaTime(player) + (CastMs(player, gem.Effect, source) ?? 1000) / 1000d;
            while (AreaTime(player) < release && current() && SourceCurrent())
                await AreaWait(PlayerUpdateRole.Minions, 25);
            if (!current() || !SourceCurrent()) return false;
            var from = NextToPlayer(player);
            return await SpawnMonster(player, variety, (byte)Math.Clamp(player.Pools.Level, 1, 100), MonsterRarity.Normal,
                from.X, from.Y, friendly: true, log: false, ownedSkills: [skill], ownedCurrent: () => current() && SourceCurrent(),
                owned: (id, body) =>
                {
                    body.DamageImmune = true;
                    body.NoRewards = true;
                    body.Attack = null;
                    state.Actor = id;
                    state.Body = body;
                    state.EnergyShieldSpent = 0;
                    ShowRemembranceLocked(player, state, 0);
                    player.Area.Buffs.Set(player.Id, new(ShaperMemoryNoChargeBuff, id));
                    ScheduleShaperMemory(player, ProjectilesFor(player), state, variant with { Effect = effect, Level = level, Stats = local },
                        from, aim, SourceCurrent);
                }) != 0;
        }
        finally { state.Pending = false; }
    }

    static void ScheduleShaperMemory(Player player, ProjectileSession session, ShaperMemoryState state,
        SupportedGem skill, (int X, int Y) from, (int X, int Y) aim, Func<bool> sourceCurrent)
    {
        uint id = state.Actor;
        var body = state.Body!;
        var area = player.Area;
        bool Alive() => sourceCurrent() && ReferenceEquals(area.Monsters.GetValueOrDefault(id), body);
        var (effect, level, own) = (skill.Effect, skill.Level, skill.Stats);
        var playerStats = CharacterPlayerStats(player);
        var stats = MergeSkillStats(playerStats, own);
        int Get(uint key) => GolemStat(stats, key);
        var catalog = SkillsFor(player);
        int castMs = Math.Max(100, catalog.CastMs(effect));
        var target = area.MonstersNear(aim, 24)
            .Where(p => p.Value is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                && Dist(p.Value.Walk.Position(AreaTime(player)), aim) <= 24)
            .OrderBy(p => Dist(p.Value.Walk.Position(AreaTime(player)), aim)).ThenBy(p => p.Key).FirstOrDefault();
        if (target.Value is not null) aim = target.Value.Walk.Position(AreaTime(player));
        session.World(id, InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y, ShaperMemorySkill, 0xffff, player.MonsterOrderFlags));
        long start = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(AreaTime(player)));
        long finish = start + ProjectileRuntime.Time(castMs / 1000d);
        state.RemoveActor = Remove;
        if (effect == Devastation)
        {
            var weapon = HandWeapon(player, AttackHand.Main);
            var (coefficient, effectiveness) = catalog.DamageCoefficients(effect, level);
            var raw = SupportedAttackDamage.Raw(weapon, Get, default, coefficient, effectiveness, melee: true);
            var conversion = SupportedAttackDamage.WithWeaponGains(DamageStats.Conversion(stats, Stats, attack: true), weapon, Get);
            long increased = SupportedAttackDamage.WeaponIncrease(weapon, Get);
            var poacherType = AddedDamageTarget(Get) ?? DamageType.Physical;
            DamagePacket WithAdded(DamageRange added) => raw.Add(poacherType, added.Scale(effectiveness / 10000d));
            DamagePacket Resolve(DamagePacket basis) => PlayerHitDamage.Resolve(basis, Get, conversion, spell: false,
                melee: true, area: true, additionalIncreased: increased,
                additional: new()
                {
                    MeleePhysicalMorePct = Get(Stat.WarBannerPhysicalDamagePlusPctFinalWithMeleeSkills),
                    AdditionalMeleePhysicalMorePct = Get(Stat.UniqueLionsRoarMeleePhysicalDamagePlusPctFinal),
                    MaximumMore = (DamageTypeHistory.Physical, Get(Stat.MaximumPhysicalAttackDamagePlusPctFinal)),
                    AttackMorePct = Get(NonInstantAttackMore),
                }).Scale(CoveredInSpidersMore(Get(Stat.CoveredInSpidersDamagePlusPctFinal)));
            var hit = Resolve(raw);
            var ailmentStats = weapon.ItemClass is not null
                ? WithWeaponHandDebuffStats(own, playerStats, weapon.LocalSources, weaponClass: weapon.ItemClass) ?? own
                : WithWeaponAilmentStats(own, weapon.LocalSources);
            var blind = BlindHitInput.Capture(playerStats, own, weapon.LocalSources);
            var rolls = HitRollsFor(playerStats).ForSkill(own.GetValueOrDefault, spell: false).ForWeapon(weapon.LocalSources);
            var resistance = HitResistMods(playerStats, own, weapon.LocalSources);
            var penetration = Penetration.Of(playerStats, Stats, attack: true, own);
            var context = new AilmentPanelStats.Context("main_hand", Spell: false, Melee: true) { WeaponStats = weapon.LocalSources };
            (MonsterIgnites.Settings Ignite, MonsterPoisons.Settings Poison) Ailments(DamagePacket basis)
            {
                var rows = AilmentPanelStats.Compute(context, basis, conversion, Get, increased);
                return (WithIgniteSpread(IgniteSettingsFrom(rows, "main_hand", Get), playerStats, own, false, "main_hand"),
                    PoisonSettingsFrom(rows, "main_hand", Get, weapon.LocalSources));
            }
            var defaultAilments = Ailments(raw);
            var critRoll = new SkillCriticalRoll(CriticalExtraRollsFor(player, playerStats, own));
            int critChance = SupportedCriticalChanceFor(player, skill, release: false, extraIncrease: 0,
                weaponCritical: null, extraBaseCrit: 0, caster: playerStats);
            int critMultiplier = SupportedCriticalMultiplier(player, skill, weapon, playerStats);
            var impale = WeaponImpaleSettings(playerStats, Stats, attack: true, own, weapon);
            var ailmentContext = new AilmentPanelStats.Context("main_hand", Spell: false, Melee: true)
                { WeaponStats = weapon.LocalSources };
            MonsterIgnites.Settings Bleed(DamagePacket basis) => BleedSettings(
                AilmentPanelStats.Compute(ailmentContext, basis, conversion, Get, increased),
                "main_hand", Get, weapon.LocalSources, melee: true, bow: false);
            var bleed = Bleed(raw);
            session.Runtime.Schedule(finish, () =>
            {
                if (Alive())
                {
                    session.World(id, InstanceProtocol.Teleport(id, aim.X, aim.Y, worldZ: InstanceProtocol.FollowTerrainZ));
                    Slam(SkillArea.Radius(ShaperMemorySlamRadius, Get, spell: false));
                }
                Remove();
            });

            void Slam(int radius)
            {
                double now = AreaTime(player);
                var random = AreaRng(player);
                foreach (var (enemyId, enemy) in area.MonstersNear(aim, radius).ToArray())
                {
                    if (enemy is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }) continue;
                    var at = enemy.Walk.Position(now);
                    if (Dist(at, aim) > radius) continue;
                    byte angle = HitAngle(at.X - aim.X, at.Y - aim.Y);
                    int blockedPct = -1;
                    if (MonsterBlocks(enemy, random, spell: false, now, own, playerStats,
                        playerId: player.Id, weapon: weapon))
                    {
                        session.World(id, InstanceProtocol.ActionHit(id, 0xffff, enemyId,
                            flags: MonsterHitFlags(blocked: true, critical: false), kind: 3, angle: angle));
                        blockedPct = MonsterBlockedDamagePct(enemy);
                        if (blockedPct == 0) continue;
                    }
                    var added = PoachersAddedPhysical(enemy, now);
                    var basis = added.IsZero ? raw : WithAdded(added);
                    var rolled = (added.IsZero ? hit : Resolve(basis)).Roll(random, rolls.DamageExtraRolls);
                    rolled = WithConditionalSupportDamageLocked(player, own, attack: true, enemy, rolled, now);
                    rolled = rolls.Against(enemy, now).ApplyDamageMultiplier(rolled, random);
                    bool critical = CanCritTarget(enemy, playerStats, now)
                        && RollCriticalStrike(player, critChance, own, attack: true, skillRoll: critRoll, playerStats: playerStats);
                    rolled = HitRollModifiers.ApplyStrikeDamage(rolled, critical, playerStats);
                    bool invert = rolls.InvertsResistance(random);
                    var (damage, _, mitigated, takenRules) = ResolveMonsterHit(enemy, rolled, critical, attack: true, now,
                        resistance, PenetrationAgainst(player, enemyId, now, penetration), invert, random);
                    double physical = rolled[DamageType.Physical].Min;
                    if (critical)
                    {
                        int multiplier = CriticalMultiplierOn(enemy, critMultiplier, now, playerStats, own, player, weapon.LocalSources);
                        damage = DamageModel.CriticalDamage(damage, multiplier);
                        physical *= Math.Max(0, critMultiplier + (double)ImpaleCriticalBonus(enemy, playerStats, own, now, player)) / 100d;
                    }
                    uint lifeBefore = enemy.Life;
                    var cull = Cull.Of(null, own, critical, spell: false) with { RecoverLifePct = 0 };
                    int chaosDamage = MonsterHitChaosDamage(enemy, mitigated, spell: false, now, damage, takenRules);
                    if (blockedPct > 0)
                    {
                        ApplyMonsterBlockedDamageLocked(player, enemy, blockedPct, damage, chaosDamage, now, allyAt: aim, cannotKill: cull.CannotKill, byMinion: true);
                        continue;
                    }
                    if (damage <= 0 || ApplyMonsterHitCoreLocked(player, enemy, damage, null, null, aim, cull, null, chaosDamage,
                        new ImpaleContact(physical, now, impale, random), critical: critical, breakdown: mitigated) is not { } accepted) continue;
                    // A killing hit inflicts its ailments too (AilmentsOnHitLocked handles the corpse).
                    var ailments = added.IsZero ? defaultAilments : Ailments(basis);
                    AilmentsOnHitLocked(player, enemyId, enemy, mitigated, spell: false, critical, 100,
                        playerStats, ailmentStats, now, random, attackGains: default,
                        projectileDamage: false, projectileFreezeChance: 0,
                        sourceEffect: effect, poison: ailments.Poison,
                        weaponWitherChance: weapon.ItemClass is not null
                            ? weapon.LocalSources?.GetValueOrDefault(
                                Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0 : 0,
                        weaponAllDamageChills: MasteryMechanics.WeaponAllDamageCanChill(playerStats,
                            own, spell: false, weapon),
                        blind: blind, hitOrigin: aim, playerHit: false, attackerSize: LivingCollision.Size(body),
                        attackerHasReversedStat: false, playerAilmentOwned: false, who: CombatActors.Self);
                    if (!enemy.Invulnerable) HallowOnMeleeHit(player, enemy, ailmentStats, now, playerStats, actor: id);
                    if (ailments.Ignite.Max > 0)
                        IgniteOnHitLocked(session, enemyId, enemy, ailments.Ignite, critical, now,
                            default(AttackAilmentGains), playerIgnite: false, ownIgnite: false, ailmentOwned: false);
                    if (physical > 0 && !enemy.Ailments.Shattered)
                        foreach (var packet in BleedOnHitLocked(player, enemyId, enemy, added.IsZero ? bleed : Bleed(basis),
                            critical, now, reflect: false, playerOwned: false, spreadOwner: player) ?? [])
                            session.World(enemyId, packet);
                    byte code = HitCode(rolled, damage, enemy.MaxLife, critical || accepted.Life == 0);
                    ushort flags = (ushort)(0x4200 | HitTypeFlag(code) | (critical ? 0x0020 : 0));
                    byte kind = 3;
                    ConsumeNativeKnockbackLocked(enemy, ref flags, ref kind, ref angle, out ushort speed, out ushort distance);
                    session.World(id, InstanceProtocol.ActionHit(id, 0xffff, enemyId,
                        flags: flags, kind: kind, code: code, angle: angle, u3c: speed, u3e: distance));
                    var stun = OwnerStun(player, effect, enemy, damage, mitigated, melee: true, spell: false,
                        critical, playerStats, own, lifeBefore,
                        weapon.LocalSources?.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct), weapon.ItemClass).NotThePlayers();
                    CommitDamage(enemyId, enemy, accepted, damage, dot: false, now, stun);
                }
            }
        }
        else if (effect == Ire)
        {
            double duration = SkillDurationModifiers.Seconds(GolemStat(own, Stat.BaseSkillEffectDuration),
                PlayerStatValues(player).GetValueOrDefault, own.GetValueOrDefault);
            long until = finish + ProjectileRuntime.Time(duration);
            long step = ProjectileRuntime.Time(.1);
            int radius = SkillArea.Radius(ShaperMemoryBeamHalfWidth, Get, spell: true);
            var centre = ((from.X + aim.X) / 2d, (from.Y + aim.Y) / 2d);
            double reach = Dist(from, aim) / 2 + radius;
            var packet = DamagePacket.Empty;
            foreach (var (type, term, increased) in new[]
            {
                (DamageType.Fire, Stat.BaseFireDamageToDealPerMinute, Stat.FireDamagePlusPct),
                (DamageType.Cold, Stat.BaseColdDamageToDealPerMinute, Stat.ColdDamagePlusPct),
                (DamageType.Lightning, Stat.BaseLightningDamageToDealPerMinute, Stat.LightningDamagePlusPct),
            })
            {
                if (DamageStats.Prohibited(type, Get)) continue;
                double more = 1;
                foreach (string stat in WintertideDotSupportMore)
                {
                    if (type != DamageType.Cold && stat is ("support_bonechill_cold_damage_+%_final"
                        or "support_hypothermia_cold_damage_over_time_+%_final")) continue;
                    more *= Math.Max(0, 1 + BrandStat(own, stat) / 100d);
                }
                double amount = GolemStat(own, term) / 600d * Math.Max(0, 1 + (DamageStats.GlobalDamageIncrease(Get) + DamageStats.SpellIncrease(Get)
                    + Get(Stat.DamageOverTimePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells)
                    + Get(Stat.ElementalDamagePlusPct) + Get(Stat.AreaDamagePlusPct)
                    + Get(increased)) / 100d)
                    * Math.Max(0, 1 + ((double)Get(Stat.DotMultiplierPlus)
                        + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d) * more
                    * Game.SupportedDotMore(type, Get)
                    * CoveredInSpidersMore(Get(Stat.CoveredInSpidersDamagePlusPctFinal));
                packet = packet.Add(type, new(amount, amount));
            }
            for (long at = finish + step; at <= until; at += step)
                session.Runtime.Schedule(at, () =>
                {
                    if (!Alive()) return;
                    double now = AreaTime(player);
                    double end = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                    double start = end - step / (double)ProjectileRuntime.QuantaPerSecond;
                    foreach (var (enemyId, enemy) in area.MonstersNear(centre, reach))
                        if (enemy is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                            && enemy.Effects[Stat.BaseCannotBeDamaged] == 0
                            && InsideBondBeam(enemy.Walk.Position(now), from, aim, radius))
                        {
                            int damage = ActorScale.Saturate((long)packet.Components.Sum(p => p.Range.Min
                                * MonsterDotTakenOver(enemy, p.Type, start, end, now)));
                            Damage(enemyId, enemy, damage, true, now);
                        }
                });
            session.Runtime.Schedule(until, () => Remove());
        }
        else
        {
            int repeatCount = 1 + Math.Max(0, GolemStat(own, Stat.SkillRepeatCount));
            var plan = SkillHitPlan.ForSkill(catalog, effect, level, 0);
            var conversion = DamageStats.Conversion(stats, Stats, attack: false);
            double effectiveness = AddedEffectiveness(player, effect, level);
            var raw = SpellHit.Resolve(plan, stats, own, conversion, effectiveness, default);
            const string projectile = "Metadata/Projectiles/ShaperProjectileLegacyRose";
            var profile = GatewayProjectileModifiers.Resolve(new ProjectileProfile(projectile)
                { Speed = 90, Radius = 2, Range = 100, Pierce = -1, DirectDamage = true }, Get, attack: false);
            var key = session.ActorKey(id, body);
            for (int i = 0; i < repeatCount; i++)
                session.Schedule(start + ProjectileRuntime.Time((i + 1d) * castMs / (1000d * repeatCount)), Alive, () =>
                    new(profile, key, key, 1, ProjectileSession.Vector(from), ProjectileSession.Vector(aim))
                    {
                        Payload = new ObjectProjectileOffense("Shaper's Despair", (_, contact) =>
                        {
                            if (!sourceCurrent() || area.Monsters.GetValueOrDefault(contact.Target.Id) is not { Hostile: true, Dead: false } enemy)
                                return ProjectileHitResult.Miss;
                            double now = contact.At / (double)ProjectileRuntime.QuantaPerSecond;
                            var pen = new Penetration.PerType(0, GolemStat(own, Stat.BaseReduceEnemyColdResistancePct), 0, 0);
                            var added = PoachersAddedPhysical(enemy, now);
                            var hit = added.IsZero ? raw : SpellHit.Resolve(plan, stats, own, conversion, effectiveness, added);
                            int damage = MonsterTakes(enemy, hit, AreaRng(player), spell: true, pen, now);
                            return Damage(contact.Target.Id, enemy, damage, false, now) ? ProjectileHitResult.Hit : ProjectileHitResult.Miss;
                        }),
                    });
            session.Runtime.Schedule(finish + ProjectileRuntime.Time(.1), () => Remove());
        }
        session.Runtime.Schedule(start + ProjectileRuntime.Time(.1), Check);

        void Check()
        {
            if (state.Actor != id) return;
            if (!Alive()) { Remove(); return; }
            session.Runtime.Schedule(session.Runtime.Now + ProjectileRuntime.Time(.1), Check);
        }

        bool Damage(uint enemyId, SpawnedMonster enemy, int amount, bool dot, double now)
        {
            // shortcut: Shaper memory beam mixes elemental DoT components into one total; reported as Cold, split per type if needed.
            if (amount <= 0 || ApplyTypedMonsterHitLocked(player, enemy, amount, 0, allyAt: from,
                damageOverTimeType: dot ? DamageType.Cold : null) is not { } hit) return false;
            CommitDamage(enemyId, enemy, hit, amount, dot, now);
            return true;
        }

        void CommitDamage(uint enemyId, SpawnedMonster enemy, MonsterHit hit, int amount, bool dot, double now, StunHit? stun = null)
        {
            if (hit.StageStarts)
            {
                CommitBossStage(player, enemyId, enemy, now);
                hit = hit with { StageStarts = false };
            }
            CommitMinionHitLocked(player, enemyId, enemy, hit, amount, now, "Shaper Memory", stun: stun, source: body, damageOverTime: dot);
            session.Enqueue(() => PublishMinionOutcomes(player));
        }

        void Remove(bool retire = false)
        {
            if (state.Actor != id) return;
            state.Actor = 0;
            state.Body = null;
            state.RemoveActor = null;
            if (ReferenceEquals(area.Monsters.GetValueOrDefault(id), body)) area.Monsters.Remove(id);
            player.MinionOrigins.TryRemove(id, out _);
            area.Buffs.Clear(player.Id, ShaperMemoryNoChargeBuff, id);
            if (retire) player.RetiredCombatObjects.Add(id);
            else session.Enqueue(() => SendWorldRemoval(player, id));
        }
    }
}
