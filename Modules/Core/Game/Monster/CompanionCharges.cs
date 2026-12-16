using GameServer.Core.World;

public static partial class Game
{
    static ChargeEvent.SkillUse? AllyChargeUse(Player player, SpawnedMonster body, int effect, bool spell, bool curse = false, bool trap = false)
    {
        if (effect < 0 || body.Dead || body.Life == 0) return null;
        var effects = body.Effects;
        if ((!spell || effects[Stat.GainXPowerChargesOnCastingASpell] == 0)
            && effects[Stat.GainFrenzyPowerEnduranceChargesOnVaalSkillUse] == 0
            && effects[Stat.GainPowerChargeOnVaalSkillUsePct] == 0
            && effects[Stat.GainPowerChargeOnCurseCastPct] == 0
            && effects[Stat.GainPowerChargeWhenThrowingTrapPct] == 0) return null;
        var skills = SkillsFor(player);
        return new(skills.IsVaal(effect), curse || CurseCatalog.All.ContainsKey(skills.EffectId(effect) ?? ""),
            trap || skills.HasType(effect, "Trapped"), spell) { Effect = effect };
    }

    // A piercing projectile or splash can land after the next swing. Keep the once-per-use rolls
    // with the companion, separate from the owner's skill and charge state.
    public sealed class CompanionCharges
    {
        readonly Dictionary<ushort, SkillCriticalRoll> actions = [];
        readonly Queue<ushort> order = [];

        public void SkillStarted(Player player, uint id, SpawnedMonster body, int effect, MonsterAttack attack, bool curse, IReadOnlyDictionary<uint, int>? skill, double now)
        {
            bool trap = attack.Trap is not null || skill?.GetValueOrDefault(Stat.IsTrap) is > 0
                || skill?.GetValueOrDefault(Stat.BaseSkillIsTrapped) is > 0;
            if (AllyChargeUse(player, body, effect, attack.Spell, curse, trap) is { } use)
                Apply(player, id, body, body.Effects, default, use, AreaRng(player), now);
        }

        public void Hit(Player player, uint id, SpawnedMonster body, SpawnedMonster target, MonsterModEffects effects,
            IReadOnlyDictionary<uint, int>? skill, WeaponProfile weapon, bool spell, bool melee, bool critical,
            ushort sequence, Random random, double now)
        {
            if (body.Dead || body.Life == 0 || !target.Hostile) return;
            bool primary = true;
            SkillCriticalRoll? use = null;
            if (sequence != 0xffff)
            {
                primary = !actions.TryGetValue(sequence, out use);
                if (primary)
                {
                    if (order.Count >= 64) actions.Remove(order.Dequeue());
                    order.Enqueue(sequence);
                    actions[sequence] = use = new(0);
                }
            }

            var hit = ChargeHit(id, body, target, skill, spell, melee, critical, primary, use, now);
            Apply(player, id, body, effects, weapon, hit, random, now);
        }

        public void Killed(Player player, uint id, SpawnedMonster body, SpawnedMonster target, MonsterModEffects effects,
            IReadOnlyDictionary<uint, int>? skill, WeaponProfile weapon, Random random, double now)
        {
            if (body.Dead || body.Life == 0 || !target.Hostile) return;
            var kill = ChargeKill(target, skill, now);
            Apply(player, id, body, effects, weapon, kill, random, now);
        }

        internal static ChargeEvent.Hit ChargeHit(uint id, SpawnedMonster body, SpawnedMonster target,
            IReadOnlyDictionary<uint, int>? skill, bool spell, bool melee, bool critical, bool primary,
            SkillCriticalRoll? use, double now)
        {
            bool marked = target.MarkCastersAtDeath?.Contains(id) ?? (target.HasCurses && target.Curses.HasMark(id, now));
            return new(critical, spell, melee, target.Rarity, Killed: target.Life == 0,
                Skill: skill is null ? null : skill.GetValueOrDefault, Primary: primary,
                Frozen: target.FrozenAtDeath ?? target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0,
                Bleeding: target.Bleeds.DiedBurning || target.Bleeds.BurningAt(now), Marked: marked,
                SelfBleeding: body.Bleeds.BurningAt(now), SelfPoisoned: body.Poisons.Stacks(now) > 0)
            {
                CriticalUse = use,
                NoArmour = AfterCorrosion(target, target.Effects.Armour(Monsters?.BaseArmour(target.Variety, target.Level) ?? 0), 5000) == 0,
                NoEvasion = AfterCorrosion(target, target.Effects.Evasion(Monsters?.BaseEvasion(target.Variety, target.Level) ?? 0), 1000) <= 0,
                Ignited = target.Ignites.Burning || target.Ignites.DiedBurning || target.Ignites.IgnitedAt(now),
                Chilled = target.ChilledAtDeath ?? target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
                Shocked = target.ShockedAtDeath ?? target.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0,
                Cursed = target.CursedAtDeath || (target.HasCurses && target.Curses.HasActive(now)),
                WitherStacks = target.Life == 0 ? target.WitherStacksAtDeath : ReadWithered(target, now).Count,
                Taunted = target.TauntedAtDeath || target.TauntedUntil > now,
            };
        }

        internal static ChargeEvent.Kill ChargeKill(SpawnedMonster target, IReadOnlyDictionary<uint, int>? skill, double now)
        {
            return new(target.Rarity, target.FrozenAtDeath ?? target.Ailments.FrozenAtDeath(now),
                target.Poisons.StacksAtDeath(now), skill is null ? null : skill.GetValueOrDefault)
            {
                Ignited = target.Ignites.Burning || target.Ignites.DiedBurning || target.Ignites.IgnitedAt(now),
                Chilled = target.ChilledAtDeath ?? target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
                Shocked = target.ShockedAtDeath ?? target.Ailments.ShockedAtDeath(now),
                Cursed = target.CursedAtDeath,
                WitherStacks = target.WitherStacksAtDeath,
                Taunted = target.TauntedAtDeath || target.TauntedUntil > now,
            };
        }

        static readonly RuleTable<SpawnedMonster, MinionChargeClock> Clocks = new();

        internal static void LostPower(SpawnedMonster body, double now) =>
            Clocks.GetOrCreateValue(body).PowerLostAt = now;

        public void Step(Player player, ActiveCompanion companion, double from, double now,
            bool channel, bool channelSpell)
        {
            var body = companion.Monster;
            if (now <= from || body.Dead || body.Life == 0 || InTown(player)) return;
            var state = Clocks.GetOrCreateValue(body);
            if (!PrepareChargeClocks(player, state, body)) return;
            AdvanceChargeClocks(player, body, state, from, now, channel, channelSpell, (gain, at) =>
            {
                if (gain.Count < 0)
                    LoseMonsterChargeLocked(player.Area, companion.EntityId, body, gain.Type, at,
                        gain.Count == ChargeGains.Gain.All ? 0 : -gain.Count);
                else
                    GrantMonsterChargeCore(player.Area, companion.EntityId, body, gain.Type, at,
                        AreaRng(player), gain.Count, allowFriendly: true);
            });
        }

        internal static void Stunned(Player player, uint id, SpawnedMonster body, MonsterModEffects effects,
            IReadOnlyDictionary<uint, int>? skill, bool melee, Random random, double now)
        {
            if (body.Dead || body.Life == 0 || !ReferenceEquals(player.Companion?.Monster, body)) return;
            Apply(player, id, body, effects, default,
                new ChargeEvent.Stun(melee, skill is null ? null : skill.GetValueOrDefault), random, now);
        }

        internal static void WhenHit(Player player, ActiveCompanion companion, MonsterModEffects effects,
            bool blocked, bool spell, bool critical, Random random, double now, bool suppressed = false)
        {
            var body = companion.Monster;
            if (body.Dead || body.Life == 0) return;
            Clocks.GetOrCreateValue(body).Hit(now);
            Apply(player, companion.EntityId, body, effects, default,
                new ChargeEvent.WhenHit(critical) { Spell = spell, Suppressed = suppressed }, random, now);
            if (blocked)
                Apply(player, companion.EntityId, body, effects, default, new ChargeEvent.Block(spell), random, now);
        }

        static void Apply(Player player, uint id, SpawnedMonster body, MonsterModEffects effects, WeaponProfile weapon,
            ChargeEvent trigger, Random random, double now)
        {
            int Get(uint key) => effects[key];
            foreach (var gain in ChargeGains.Roll(player, trigger, Get, weapon, random))
            {
                if (gain.Count < 0)
                    LoseMonsterChargeLocked(player.Area, id, body, gain.Type, now,
                        gain.Count == ChargeGains.Gain.All ? 0 : -gain.Count);
                else if (!ChargeTriggers.CannotGain(gain.Type, Get))
                {
                    GrantMonsterChargeCore(player.Area, id, body, gain.Type, now, random,
                        gain.ToMaximum ? MonsterChargeMaximum(body, gain.Type) : gain.Count, allowFriendly: true);
                }
            }
        }
    }
}
