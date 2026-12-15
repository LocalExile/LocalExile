using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int PlacedCorpseSearchRadius = 60;

    static bool DetonateDeadEffect(string? effect) => effect is "DetonateDead" or "DetonateDeadAltX" or "DetonateDeadAltY" or "VaalDetonateDead";
    static bool VolatileDeadEffect(string? effect) => effect is "VolatileDead" or "VolatileDeadAltX" or "VolatileDeadAltY";
    static bool CorpseDamageSpell(string? effect) => DetonateDeadEffect(effect) || VolatileDeadEffect(effect);

    static bool NeedsDetonateDeadCorpseAdmission(Player player, ushort skillId, int effect) =>
        DetonateDeadEffect(SkillsFor(player).EffectId(effect))
        && !IsTotemSkill(player, skillId)
        && PlacedKind(SupportedSkill(player, skillId)) is { Trap: false, Mine: false };

    internal static bool DetonateDeadUsable(SpawnedMonster m, string? effect) => IsCorpse(m) && m.Hostile && !m.Ailments.Shattered
        && (effect != "DetonateDeadAltX" || !m.CreatedAsCorpse);

    internal static bool TotemDetonateDeadCorpseNearLocked(Player player, (int X, int Y) centre, string? effect,
        double range, double now) =>
        player.Area.SyncDeadMonsters().Any(entry => DetonateDeadUsable(entry.Monster, effect)
            && Dist(entry.Monster.Walk.Position(now), centre) <= range);

    internal static bool PlacedCremationCorpseNearLocked(Player player, (int X, int Y) centre, double now) =>
        player.Area.Monsters.Values.Any(monster => IsCorpse(monster) && monster.Hostile && !monster.Ailments.Shattered
            && Dist(monster.Walk.Position(now), centre) <= PlacedCorpseSearchRadius);

    static bool DetonateDeadCorpseNearLocked(Player player, (int X, int Y) centre, string? effect, double now)
    {
        foreach (var (_, m) in player.Area.SyncDeadMonsters())
            if (DetonateDeadUsable(m, effect) && Dist(m.Walk.Position(now), centre) <= PlacedCorpseSearchRadius)
                return true;
        return false;
    }

    // The corpse a Detonate Dead cast would detonate: the same eligibility and reach check the timed
    // release uses (including any Spell Cascade or Beidat extra areas), so admission and release agree.
    internal static bool DetonateDeadCorpseInReachLocked(Player player, ushort skillId, int effect,
        (int X, int Y) from, (int X, int Y) aim, uint targetId, double now)
    {
        string? effectId = SkillsFor(player).EffectId(effect);
        if (targetId != 0
            ? player.Area.Monsters.TryGetValue(targetId, out var direct) && DetonateDeadUsable(direct, effectId)
            : DetonateDeadCorpseNearLocked(player, aim, effectId, now))
            return true;

        var supported = SupportedSkill(player, skillId);
        var cascadeAreas = SpellCascadeAreas(player, effect, supported.Stats, from, aim);
        int beidatExtra = BeidatExtraAreasLocked(player, skillId, supported, now);
        if (beidatExtra > 0)
            AppendBeidatAreas(player, effect, supported.Stats, from, aim, beidatExtra, cascadeAreas);
        foreach (var area in cascadeAreas)
            if (DetonateDeadCorpseNearLocked(player, area, effectId, now))
                return true;
        return false;
    }

    public sealed partial class ProjectileSession
    {
        internal const int DetonateDeadChainLimit = 8;
        internal static double DetonateDeadChainGap(int index) => Math.Max(.04, .22 - .023 * index);

        const string DetonateDeadArt = "Metadata/Effects/Spells/detonate_dead_v2/blast_scalable.ao";

        internal void ShowCorpseExplosionEffect((int X, int Y) at, int radius, double duration = .5) =>
            Effect(at.X, at.Y, DetonateDeadArt, ProjectileRuntime.Time(duration), radius);

        internal void SchedulePlacedDetonateDead(PlacedAreaHit placement, Func<bool> current)
        {
            Runtime.Schedule(Runtime.Now, () =>
            {
                if (!Active || !current()) return;
                var device = placement.Device;
                string? effect = SkillsFor(Player).EffectId(device.Effect);
                bool scavenging = effect == "DetonateDeadAltX";
                bool chaining = effect == "DetonateDeadAltY";
                int count = scavenging ? 1 : chaining ? DetonateDeadChainLimit
                    : DetonateDeadCorpseCount(device.Own, device.Offense?.Caster ?? CharacterPlayerStats(Player));
                int radius = SkillRadius(Player, device.Own, spell: true, device.Effect);
                Detonate(ProjectileWorldTime(Player), 0);

                void Detonate(double now, int index)
                {
                    var next = PlacedSpellCorpses(device.At, PlacedCorpseSearchRadius, now)
                        .FirstOrDefault(entry => DetonateDeadUsable(entry.Value, effect));
                    if (next.Value is not { } corpse) return;
                    var at = corpse.Walk.Position(now);
                    ConsumeSpellCorpse(next.Key, corpse, now, playerConsumes: false);
                    Effect(at.X, at.Y, DetonateDeadArt, ProjectileRuntime.Time(1), radius);
                    if (!scavenging) placement.Apply(Player, at, radius, now);
                    ApplyCorpseExplosion(device.Skill, corpse.MaxLife, at, radius, now, placement);
                    if (index + 1 >= count || !Active || !current()) return;
                    if (!chaining)
                    {
                        Detonate(now, index + 1);
                        return;
                    }

                    Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(DetonateDeadChainGap(index)), () =>
                    {
                        if (Active && current()) Detonate(ProjectileWorldTime(Player), index + 1);
                    });
                }
            });
        }

        internal int DetonateDeadCorpseCount(IReadOnlyDictionary<uint, int> skill, IReadOnlyDictionary<uint, int> caster)
        {
            const uint key = Stat.DetonateDeadPctChanceToDetonateAdditionalCorpse;
            int chance = (int)Math.Clamp((long)skill.GetValueOrDefault(key) + caster.GetValueOrDefault(key), 0, 100);
            return chance > 0 && RandomRolls.Chance(chance, 100, AreaRng(Player)) ? 2 : 1;
        }

        IEnumerable<KeyValuePair<uint, SpawnedMonster>> PlacedSpellCorpses((int X, int Y) at, int radius, double now) =>
            Player.Area.Monsters.Where(entry => IsCorpse(entry.Value) && entry.Value.Hostile && !entry.Value.Ailments.Shattered
                && Dist(entry.Value.Walk.Position(now), at) <= radius)
            .OrderBy(entry => Dist(entry.Value.Walk.Position(now), at)).ThenBy(entry => entry.Key);

        internal void ConsumeSpellCorpse(uint id, SpawnedMonster corpse, double now, bool playerConsumes = true)
        {
            corpse.CorpseConsumed = true;
            if (playerConsumes)
            {
                NoteCorpseConsumedLocked(Player, corpse);
                Player.RecentEvents.Record(StatConditions.ConsumedCorpse, now);
            }
            Player.Area.Monsters.Remove(id);
            Player.Instance.World.MonsterOrigins.TryRemove(id, out _);
            WorldRecords(id, () => [InstanceProtocol.RemoveObject(id)], remove: true);
        }

        internal void ApplyCorpseExplosion(ushort skill, uint life, (int X, int Y) at, int radius, double now,
            PlacedAreaHit? placement = null, double more = 1, bool minionExplosion = false, bool totem = false)
        {
            var owner = CharacterPlayerStats(Player);
            var supported = SupportedSkill(Player, skill);
            var device = placement?.Device;
            bool playerHit = device is null && !totem;
            var caster = device?.Offense?.Caster ?? (playerHit ? owner : TotemCasterStats(owner));
            var own = device?.Own ?? supported.Stats;
            var combined = MergeSkillStats(caster, own);
            int Get(uint stat) => GolemStat(combined, stat);
            int perMille = Get(Stat.CorpseExplosionMonsterLifePermillageFire);
            int chaosPct = minionExplosion ? 0 : Get(Stat.CorpseExplosionMonsterLifePctChaos);
            // Some effects, including Royale Cremation, store the same base as a whole percent; Stalking Pustule deals chaos.
            bool chaosExplosion = !minionExplosion && perMille == 0 && chaosPct > 0;
            double fraction = minionExplosion ? Get(Stat.SkillMinionExplosionLifePct) / 100d
                : perMille != 0 ? perMille / 1000d
                : chaosExplosion ? chaosPct / 100d
                : Get(Stat.CorpseExplosionMonsterLifePct) / 100d;
            double basis = life * fraction;
            if (basis <= 0) return;
            var packet = DamagePacket.Of(chaosExplosion ? DamageType.Chaos : DamageType.Fire, basis, basis);
            var conversion = DamageStats.Conversion(combined, Stats, attack: null);
            var modifiers = supported.Supports.SelectMany(s => s.Stats).Select(s => (s.Key, s.Value)).ToList();
            var types = Supports.Of(supported.Effect)?.Types.ToHashSet() ?? [];
            double multiplier = placement?.DamageMore ?? more;
            DamagePacket ResolveHit(DamagePacket damage) => PlayerHitDamage.Resolve(damage, Get, conversion,
                spell: false, area: true, projectile: false,
                supportModifiers: modifiers, skillTypes: types, secondary: true).Scale(multiplier);
            var hit = ResolveHit(packet);
            double addedEffectiveness = SkillsFor(Player).DamageCoefficients(supported.Effect, supported.Level).Added / 10000d;
            var rng = AreaRng(Player);
            var hitRolls = HitRollsFor(caster).ForSkill(own.GetValueOrDefault, spell: false,
                elementalSkill: IsElementalSkill(Player, supported.Effect));
            var mods = HitResistMods(caster, own);
            var penetration = Penetration.Of(caster, Stats, false, own);
            var ailmentRows = AilmentPanelStats.Compute(new("secondary", false) { CapturePoisonAgainstVines = true }, packet, conversion, Get);
            var ignite = RepeatAilment(IgniteSettingsFrom(ailmentRows, "secondary", Get, Player), multiplier);
            var poison = RepeatAilment(PoisonSettingsFrom(ailmentRows, "secondary", Get, player: Player), multiplier);
            var blind = BlindHitInput.Capture(caster, own);
            bool scavenging = SkillsFor(Player).EffectId(supported.Effect) == "DetonateDeadAltX";
            var criticalRoll = scavenging ? new SkillCriticalRoll(CriticalExtraRollsFor(Player, caster, own)) : null;
            int criticalChance = scavenging ? SupportedCriticalChance(Player, skill) : 0;
            var cull = playerHit ? Cull.Of(null, own, critical: false, spell: false) : default;
            var leech = playerHit ? SecondaryHitLeechSources(caster, own) : null;

            foreach (var (id, monster) in Player.Area.MonstersNear(at, radius).ToArray())
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                    || MonsterAsleep(Player, id) || Dist(monster.Walk.Position(now), at) > radius
                    || !MonsterPresent(Player, id, monster)) continue;
                var added = PoachersAddedPhysical(monster, now).Scale(addedEffectiveness);
                var contact = added.IsZero ? hit : ResolveHit(packet.Add(DamageType.Physical, added));
                if (contact.IsZero) continue;
                bool critical = scavenging && CanCritTarget(monster, caster, now)
                    && RollCriticalStrike(Player, CriticalChanceOn(Player, id, criticalChance, null),
                        own, attack: false, skillRoll: criticalRoll, playerStats: caster);
                var rolled = contact.Roll(rng, hitRolls.DamageExtraRolls);
                if (scavenging)
                {
                    rolled = hitRolls.ForCriticalStrike(critical, caster, own).ApplyDamageMultiplier(rolled, rng);
                    rolled = WithConditionalSupportDamageLocked(Player, own, attack: false, monster,
                        GameEvents.WithOutgoingDamage(Player, caster, monster, rolled), now);
                }
                rolled = HitRollModifiers.ApplyStrikeDamage(rolled, critical, caster);
                bool invert = hitRolls.InvertsResistance(rng);
                var (damage, _, resisted, takenRules) = ResolveMonsterHit(monster,
                    rolled, critical, attack: false, now, mods, PenetrationAgainst(Player, id, now, penetration),
                    invert, rng, trapOrMine: device is not null, spell: false);
                int criticalMultiplier = critical ? CriticalMultiplierOn(monster, SupportedCriticalMultiplier(Player, skill), now, caster, own) : 100;
                if (critical) damage = DamageModel.CriticalDamage(damage, criticalMultiplier);
                int chaos = MonsterHitChaosDamage(monster, resisted, spell: false, now, damage, takenRules);
                uint lifeBefore = monster.Life;
                void LeechFromHit() => LeechOnHitTargetLocked(Player, monster,
                    MonsterTakenComponents(monster, resisted, spell: false, now, takenRules), damage, leech!, id, critical: critical);
                if (ApplyTypedMonsterHitLocked(Player, monster, damage, chaos,
                        playerStats: playerHit ? caster : null, allyAt: playerHit ? null : at, cull: cull, critical: critical,
                        onAccepted: leech is null ? null : LeechFromHit, breakdown: resisted) is not { } accepted) continue;
                if (playerHit && scavenging) CrueltyOnHitLocked(Player, skill, damage, lifeBefore, monster.MaxLife, own, now);
                if (device?.Mine == true) LeechPlacedMineHitLocked(Player, monster, resisted, spell: false, damage, now, owner, critical, id);
                if (accepted.StageStarts)
                {
                    CommitProjectileBossStage(this, id, monster, Runtime.Now);
                    accepted = accepted with { StageStarts = false };
                }
                if (!monster.Dead && damage > 0)
                {
                    bool previousSecondary = Player.Reservations.Secondary;
                    Player.Reservations.Secondary = true;
                    try
                    {
                        AilmentsOnHitLocked(Player, id, monster, resisted, spell: false, critical, criticalMultiplier,
                            caster, own, now, rng, sourceEffect: supported.Effect, poison: poison, sourceSkill: skill, blind: blind,
                            hitOrigin: at, playerHit: playerHit, attackerHasReversedStat: playerHit,
                            decay: totem ? new(DecayActor.Totem)
                                : device is not null ? new(device.Mine ? DecayActor.Mine : DecayActor.Trap) : default);
                        IgniteOnHitLocked(this, id, monster, ignite, critical, now, playerIgnite: playerHit);
                    }
                    finally { Player.Reservations.Secondary = previousSecondary; }
                }
                if (!playerHit) OwnedKillLocked(monster, accepted.Life);
                StunHit? stun = scavenging ? OwnerStun(Player, supported.Effect, monster, damage, resisted, melee: false,
                    spell: false, critical, caster, own, lifeBefore, localStunReduction: 0) with
                    { Owner = playerHit ? Player : null } : null;
                CommitAcceptedHitLocked(Player, id, monster, accepted, damage, now,
                    minionExplosion ? "Bodyswap minion explosion" : "corpse explosion", playerKill: playerHit, skill: own, stun: stun);
            }
        }
    }
}
