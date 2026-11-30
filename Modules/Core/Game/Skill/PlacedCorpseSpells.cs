using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static bool DetonateDeadEffect(string? effect) => effect is "DetonateDead" or "DetonateDeadAltX" or "DetonateDeadAltY" or "VaalDetonateDead";
    static bool VolatileDeadEffect(string? effect) => effect is "VolatileDead" or "VolatileDeadAltX" or "VolatileDeadAltY";
    static bool CorpseDamageSpell(string? effect) => DetonateDeadEffect(effect) || VolatileDeadEffect(effect);

    public sealed partial class ProjectileSession
    {
        const int PlacedCorpseSearchRadius = 60;
        const int DetonateDeadChainLimit = 8;
        static double DetonateDeadChainGap(int index) => Math.Max(.04, .22 - .023 * index);

        const string DetonateDeadArt = "Metadata/Effects/Spells/detonate_dead_v2/blast_scalable.ao";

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
                        .FirstOrDefault(entry => !scavenging || !entry.Value.CreatedAsCorpse);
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

        int DetonateDeadCorpseCount(IReadOnlyDictionary<uint, int> skill, IReadOnlyDictionary<uint, int> caster)
        {
            const uint key = Stat.DetonateDeadPctChanceToDetonateAdditionalCorpse;
            int chance = (int)Math.Clamp((long)skill.GetValueOrDefault(key) + caster.GetValueOrDefault(key), 0, 100);
            return chance > 0 && RandomRolls.Chance(chance, 100, AreaRng(Player)) ? 2 : 1;
        }

        IEnumerable<KeyValuePair<uint, SpawnedMonster>> PlacedSpellCorpses((int X, int Y) at, int radius, double now) =>
            Player.Area.Monsters.Where(entry => IsCorpse(entry.Value) && entry.Value.Hostile && !entry.Value.Ailments.Shattered
                && Dist(entry.Value.Walk.Position(now), at) <= radius)
            .OrderBy(entry => Dist(entry.Value.Walk.Position(now), at)).ThenBy(entry => entry.Key);

        // The corpse a Detonate Dead cast would detonate: the same eligibility and reach
        // check the timed release uses, so the pre-cast admission and the release agree.
        internal bool DetonateDeadCorpseInReach((int X, int Y) aim, uint targetId, string? effect, double now)
        {
            if (targetId != 0)
                return Player.Area.Monsters.TryGetValue(targetId, out var direct) && DetonateDeadUsable(direct, effect);
            return PlacedSpellCorpses(aim, PlacedCorpseSearchRadius, now).Any(entry => DetonateDeadUsable(entry.Value, effect));
        }

        internal bool DetonateDeadUsable(SpawnedMonster m, string? effect) => IsCorpse(m) && m.Hostile && !m.Ailments.Shattered
            && (effect != "DetonateDeadAltX" || !m.CreatedAsCorpse);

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
            // Some effects, including Royale Cremation, store the same base as a whole percent.
            double fraction = minionExplosion ? Get(Stat.SkillMinionExplosionLifePct) / 100d
                : perMille != 0 ? perMille / 1000d : Get(Stat.CorpseExplosionMonsterLifePct) / 100d;
            double basis = life * fraction;
            if (basis <= 0) return;
            var packet = DamagePacket.Of(DamageType.Fire, basis, basis);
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
            var ailmentRows = AilmentPanelStats.Compute(new("secondary", false), packet, conversion, Get);
            var ignite = RepeatAilment(IgniteSettingsFrom(ailmentRows, "secondary", Get), multiplier);
            var poison = RepeatAilment(PoisonSettingsFrom(ailmentRows, "secondary", Get), multiplier);
            var blind = BlindHitInput.Capture(caster, own);

            foreach (var (id, monster) in Player.Area.MonstersNear(at, radius).ToArray())
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                    || MonsterAsleep(Player, id) || Dist(monster.Walk.Position(now), at) > radius
                    || !MonsterPresent(Player, id, monster)) continue;
                var added = PoachersAddedPhysical(monster, now).Scale(addedEffectiveness);
                var contact = added.IsZero ? hit : ResolveHit(packet.Add(DamageType.Physical, added));
                if (contact.IsZero) continue;
                var (damage, _, resisted, takenRules) = ResolveMonsterHit(monster,
                    contact.Roll(rng, hitRolls.DamageExtraRolls), critical: false, attack: false, now, mods, penetration,
                    hitRolls.InvertsResistance(rng), rng, trapOrMine: device is not null, spell: false);
                int chaos = MonsterHitChaosDamage(monster, resisted, spell: false, now, damage, takenRules);
                if (ApplyTypedMonsterHitLocked(Player, monster, damage, chaos,
                        playerStats: playerHit ? caster : null, allyAt: playerHit ? null : at) is not { } accepted) continue;
                if (device?.Mine == true) LeechPlacedMineHitLocked(Player, monster, resisted, spell: false, damage, now, owner, id);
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
                        AilmentsOnHitLocked(Player, id, monster, resisted, spell: false, critical: false, 100,
                            caster, own, now, rng, sourceEffect: supported.Effect, poison: poison, sourceSkill: skill, blind: blind,
                            hitOrigin: at, playerHit: playerHit, attackerHasReversedStat: playerHit,
                            decay: totem ? new(DecayActor.Totem)
                                : device is not null ? new(device.Mine ? DecayActor.Mine : DecayActor.Trap) : default);
                        IgniteOnHitLocked(this, id, monster, ignite, critical: false, now, playerIgnite: playerHit);
                    }
                    finally { Player.Reservations.Secondary = previousSecondary; }
                }
                if (!playerHit) OwnedKillLocked(monster, accepted.Life);
                CommitAcceptedHitLocked(Player, id, monster, accepted, damage, now,
                    minionExplosion ? "Bodyswap minion explosion" : "corpse explosion", playerKill: playerHit, skill: own);
            }
        }
    }
}
