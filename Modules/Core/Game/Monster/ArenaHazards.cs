using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>Arena ground contacts: typed degeneration, ordinary hit defences and shared native actors.</summary>
public static class ArenaHazards
{
    internal static bool Untargetable(Player c, SpawnedMonster m) =>
        c.Layout.Id == Yugul.Area && m.Variety?.Id is "Metadata/Monsters/Frog/FrogGod/SilverOrb" or "Metadata/Monsters/Frog/FrogGod/SilverPoolTurret"
        || c.Layout.Id == SolarisLunaris.Area && SolarisLunaris.IsCelestial(m.Variety);
    public sealed class Exposure
    {
        internal double Last = double.NaN;
        internal readonly double[] Carry = new double[5];
        internal readonly Dictionary<uint, GroundCarry> MinionCarry = [];
        internal readonly Dictionary<uint, double[]> TypedMinionCarry = [];
        internal ushort Fear;
        internal int FearValue;
    }
    internal readonly record struct GroundCarry(double Damage, double Healing)
    {
        public GroundCarry Apply(SpawnedMonster monster, double total, double elemental, out int damage, out bool healed)
        {
            bool converts = monster.Effects[global::Stat.BaseElementalDamageHeals] != 0;
            double health = converts ? Math.Max(0, elemental) + Healing : 0;
            double harm = Math.Max(0, total - (converts ? elemental : 0)) + Damage;
            long wholeHealing = (long)Math.Min(int.MaxValue, Math.Floor(health));
            damage = (int)Math.Min(int.MaxValue, Math.Floor(harm));
            healed = RecoverMinionElementalDamageAsLife(monster, wholeHealing);
            return new(harm - damage, health - wholeHealing);
        }
    }

    internal static int Stat(Player c, int effect, byte level, uint name)
    {
        var cat = SkillsFor(c);
        return name is var key ? cat.EffectStats(effect, cat.MaxLevelAt(effect, level))
            .Where(s => s.Item1 == key).Sum(s => s.Item2) : 0;
    }
    internal static DamagePacket Dot(Player c, int effect, byte level, bool minion)
    {
        var result = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            double value = Stat(c, effect, level, global::Stat.Of($"base_{type.ToString().ToLowerInvariant()}_damage_to_deal_per_minute")) / 60d;
            if (value > 0) result = result.Add(type, new(value, value));
        }
        return result.Scale(minion ? Math.Max(0, 1 + Stat(c, effect, level,
            global::Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d) : 1);
    }

    internal static void RetireObjects(GameArea area, uint[] ids)
    {
        if (ids.Length == 0) return;
        void Remove(GameArea world)
        {
            foreach (uint objectId in ids)
                world.Delta.RemoveSharedObject(objectId, InstanceProtocol.RemoveObject(objectId));
        }
        if (area.Driven && !area.Owned) area.Defer(Remove);
        else Remove(area);
    }

    internal static (int X, int Y) DodgeCell((int X, int Y) from, (int X, int Y) facing, int direction, double distance)
    {
        var delta = direction switch
        {
            0 => (facing.Y, -facing.X),
            1 => (-facing.Y, facing.X),
            2 => facing,
            3 => (-facing.X, -facing.Y),
            _ => (0, 0),
        };
        double magnitude = Math.Sqrt((double)delta.Item1 * delta.Item1 + (double)delta.Item2 * delta.Item2);
        return magnitude == 0 ? from : (from.X + (int)Math.Round(delta.Item1 * distance / magnitude),
            from.Y + (int)Math.Round(delta.Item2 * distance / magnitude));
    }

    internal static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
    internal static (int X, int Y) Landing(Player player, SpawnedMonster boss, (int X, int Y) from, (int X, int Y) aim)
    {
        var end = from;
        int size = Math.Max(0, LivingCollision.Size(boss));
        foreach (var cell in ClientPathfinder.Line(from, aim).Skip(1))
        {
            if (!player.Layout.WalkableFor(cell.X, cell.Y, size) || player.Barrier.Contains(cell)) break;
            end = cell;
        }
        return end;
    }

    internal static (int X, int Y) Toward((int X, int Y) from, (int X, int Y) to, double distance)
    {
        double d = Distance(from, to);
        if (d <= distance) return to;
        return ((int)Math.Round(from.X + (to.X - from.X) * distance / d), (int)Math.Round(from.Y + (to.Y - from.Y) * distance / d));
    }
    /// <param name="actorSource">False when <paramref name="id"/> is an object without an Actor on the client (an effect):
    /// the client hands S→C 0x1af to the object's Actor without checking that it has one and faults (0x141e977f0), so
    /// such a hit skips 0x1af and keeps only the life and recovery updates.</param>
    public static Task Hit(Player p, uint id, SpawnedMonster source, MonsterAttack attack,
        Func<(int X, int Y), bool> inside, Func<bool> current, double minionFactor = 1, bool actorSource = true) =>
        Hit(p, id, source, attack, inside, current, minionFactor, actorSource, affectsMinions: true);

    internal static async Task Hit(Player p, uint id, SpawnedMonster source, MonsterAttack attack,
        Func<(int X, int Y), bool> inside, Func<bool> current, double minionFactor, bool actorSource, bool affectsMinions,
        Func<uint, bool>? contact = null)
    {
        MonsterHitOutcome? outcome = null;
        await SendWorldRecord(p, id, [], null, atGate: () =>
        {
            if (!CurrentGameWork || !current() || p.Closed || p.LeavingArea || p.PendingTransfer is not null
                || p.Paused || InGracePeriod(p)) return null;
            double now = Math.Max(AreaTime(p), ProjectileWorldTime(p));
            if (affectsMinions) ObserveHazardContacts(p, actorSource ? id : 0, source, attack, inside, now);
            var minion = attack with { Damage = attack.Damage.Scale(minionFactor) };
            foreach (var g in affectsMinions
                ? p.Golems.All.Values.Concat(p.Reservations.Fighters.Values).Concat(p.Summons.Fighters.Values).ToArray() : [])
                if (!g.Monster.Dead && inside(g.Monster.Walk.Position(now)) && contact?.Invoke(g.Id) != false)
                    GolemTakeHitLocked(p, g, id, source, minion, now, area: true, actorSource);
            if (affectsMinions && p.Companion is { } comp && CompanionAliveInArea(p, comp)
                && inside(comp.Monster.Walk.Position(now)) && contact?.Invoke(comp.EntityId) != false)
                CompanionTakeEnemyHitLocked(p, comp, id, source, minion, now, area: true, actorSource: actorSource);
            if (p.PlayerLife == 0 || !inside(p.Walk.Position(now)) || contact?.Invoke(p.Id) == false) return null;
            outcome = CommitMonsterHitLocked(p, id, source, attack, now, p.Walk.Position(now),
                source.Walk.Position(now), false, p.NextActionSequence());
            return outcome is null ? null : actorSource ? outcome.HitPacket : [];
        });
        if (outcome is not null) await PresentMonsterHit(p, id, outcome);
    }
    public static async Task Ground(Player p, Exposure e, double now,
        Func<(int X, int Y), bool, DamagePacket> rawAt, Func<bool> current, bool affectsMinions = true)
    {
        double seconds = double.IsNaN(e.Last) ? 0 : Math.Clamp(now - e.Last, 0, .5); e.Last = now;
        if (seconds == 0) return;
        bool shieldChanged = false, manaChanged = false, died = false;
        await SendWorldRecord(p, p.Id, [], null, atGate: () =>
        {
            if (!CurrentGameWork || !current() || p.Closed || p.LeavingArea || p.Paused || InGracePeriod(p)) return null;
            var stats = CharacterPlayerStats(p);
            int Get(uint key) => stats.GetValueOrDefault(key);
            var raw = p.PlayerLife == 0 || p.Immune || Get(global::Stat.BaseCannotBeDamaged) != 0 ? DamagePacket.Empty
                : PlayerDamageTaken.ShiftOverTime(rawAt(p.Walk.Position(now), false), Get);
            var immune = PlayerImmunities(p); uint before = p.PlayerLife; uint reservedBefore = p.PlayerReservedLife; double shield = p.EnergyShield.Current;
            uint manaBefore = p.PlayerMana;
            int loss = 0;
            foreach (var type in DamageTypes.ConversionOrder)
            {
                int slot = (int)type;
                double resistance = type == DamageType.Physical ? PlayerDamageReduction(p, stats).Physical
                    : Math.Min(Resistance(p, type) + (type == DamageType.Chaos ? Get(global::Stat.AdditionalChaosResistanceAgainstDamageOverTimePct) : 0), MaxResistance(p, type));
                int conditional = type == DamageType.Physical && p.Walk.Moving(now) ? Get(global::Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving)
                    : type == DamageType.Chaos && p.InCausticCloud ? Get(global::Stat.ChaosDamageTakenOverTimePlusPctWhileInCausticCloud) : 0;
                double factor = PlayerAilmentDamageTakenFactor(p, now, Get(global::Stat.BaseDamageTakenPlusPct)
                    + Get(global::Stat.DegenEffectPlusPct) + conditional
                    + Get(global::Stat.Of(type.ToString().ToLowerInvariant() + "_damage_taken_+%")))
                    * PlayerFinalOverTimeTakenFactor(p, Get, p.FlaskEffects.AnyLife);
                double amount = (immune.Contains(type) ? 0 : raw[type].Min * Math.Max(0, 1 - resistance / 100d) * seconds * factor) + e.Carry[slot];
                int damage = (int)Math.Min(int.MaxValue, Math.Floor(amount)); e.Carry[slot] = amount - damage;
                loss += type == DamageType.Chaos
                    ? DamagePlayerChaosOverTime(p, damage, now, stats)
                    : DamagePlayerNonChaosOverTime(p, type, damage, now, Get);
            }
            loss = PlayerDamageTaken.ApplyDissolutionLifeDamage(p, loss, now, stats);
            uint lifeAfter = VaalImmortalCallLife(p, (uint)Math.Max(0, (long)p.PlayerLife - loss), now);
            RecordRechargeLifeDamage(p, (long)p.PlayerLife - lifeAfter, now, stats);
            p.PlayerLife = lifeAfter;
            shieldChanged = shield != p.EnergyShield.Current;
            manaChanged = manaBefore != p.PlayerMana;
            if (died = before > 0 && p.PlayerLife == 0) { p.InvalidateIncomingHits(); RecordHardcoreDeath(p); }
            foreach (var g in affectsMinions
                ? p.Golems.All.Values.Concat(p.Reservations.Fighters.Values).Concat(p.Summons.Fighters.Values).ToArray() : [])
            {
                if (g.Monster.Dead || GolemIgnoresDots(g)) continue;
                var packet = rawAt(g.Monster.Walk.Position(now), true);
                if (!e.TypedMinionCarry.TryGetValue(g.Id, out var carry)) e.TypedMinionCarry[g.Id] = carry = new double[5];
                long lifeDamage = 0;
                bool healed = false;
                uint shieldBefore = g.ShieldPool.Current;
                bool chaosBypasses = g.Monster.Effects[global::Stat.ChaosDamageDoesNotBypassEnergyShield] == 0
                    && g.Monster.Effects[global::Stat.VirtualChaosDamageDoesNotBypassEnergyShield] == 0;
                foreach (var type in DamageTypes.ConversionOrder)
                {
                    int slot = (int)type;
                    double amount = packet[type].Min * MinionGroundDamageTaken(p, g, type, now) * seconds + carry[slot];
                    int damage = (int)Math.Min(int.MaxValue, Math.Floor(amount)); carry[slot] = amount - damage;
                    if (DamageTypes.IsElemental(type) && g.Monster.Effects[global::Stat.BaseElementalDamageHeals] != 0)
                    { healed |= RecoverMinionElementalDamageAsLife(g.Monster, damage); continue; }
                    lifeDamage += g.ShieldPool.Damage(damage, type == DamageType.Chaos && chaosBypasses, now);
                }
                bool minionShieldChanged = shieldBefore != g.ShieldPool.Current;
                if (minionShieldChanged) PublishEnergyShieldLocked(p, g);
                g.Monster.Life = (uint)Math.Max(0, (long)g.Monster.Life - lifeDamage);
                if (lifeDamage > 0) MinionHeldAtOneLife(p, g, now);
                if (minionShieldChanged || lifeDamage > 0 || healed) p.Minions.OutputQueue.Add(new([], "arena ground changes minion life", g.Id, g.Monster, PlayerMinions.OutputKind.Life,
                    DeathKind: DotDeathKind(g.Monster, g.Monster.Life)));
                if (g.Monster.Life == 0) GolemDieLocked(p, g, now);
            }
            if (affectsMinions && p.Companion is { } comp && CompanionAliveInArea(p, comp)
                && !comp.Monster.Invulnerable && comp.Monster.Effects[global::Stat.BaseCannotBeDamaged] == 0)
            {
                var packet = rawAt(comp.Monster.Walk.Position(now), true);
                if (!packet.IsZero)
                {
                    if (!e.TypedMinionCarry.TryGetValue(comp.EntityId, out var carry))
                        e.TypedMinionCarry[comp.EntityId] = carry = new double[5];
                    bool chaosBypasses = comp.Monster.Effects[global::Stat.KeystoneChaosInoculation] == 0
                        && comp.Monster.Effects[global::Stat.ChaosDamageDoesNotBypassEnergyShield] == 0
                        && comp.Monster.Effects[global::Stat.VirtualChaosDamageDoesNotBypassEnergyShield] == 0;
                    int nonChaosDot = 0, chaosDot = 0;
                    foreach (var type in DamageTypes.ConversionOrder)
                    {
                        int slot = (int)type;
                        if (comp.Monster.Effects.IsImmuneTo(type)) { carry[slot] = 0; continue; }
                        var res = MonsterHitResistance(comp.Monster, type, default, now);
                        double factor = type == DamageType.Physical
                            ? Math.Max(0, 1 - Math.Min(90, comp.Monster.Effects.PhysicalReduction) / 100.0)
                            : Math.Max(0, 1 - Math.Min(res.Value, res.Maximum) / 100.0);
                        double amount = packet[type].Min * factor * seconds + carry[slot];
                        int dmg = (int)Math.Min(int.MaxValue, Math.Floor(amount));
                        carry[slot] = amount - dmg;
                        if (type == DamageType.Chaos) chaosDot += dmg;
                        else nonChaosDot += dmg;
                    }
                    if (nonChaosDot > 0 || chaosDot > 0)
                    {
                        if (comp.ApplyTypedDamageLocked is { } applyTyped)
                        {
                            if (nonChaosDot > 0) applyTyped(p, nonChaosDot, false, now);
                            if (chaosDot > 0 && !comp.Monster.Dead && comp.Monster.Life > 0)
                                applyTyped(p, chaosDot, chaosBypasses, now);
                        }
                        else if (comp.ApplyDamageLocked is { } apply)
                            apply(p, nonChaosDot + chaosDot, now);
                    }
                }
            }
            return before == p.PlayerLife && reservedBefore == p.PlayerReservedLife
                ? null
                : InstanceProtocol.LifeUpdate(p.Id, p.PlayerLife, p.PlayerReservedLife,
                    u2c: p.PlayerLife == 0 ? InstanceProtocol.DeathKindDegen : InstanceProtocol.DeathKindNormal);
        });
        if (shieldChanged) await SendPlayerEnergyShield(p);
        if (manaChanged) await SendPlayerMana(p, "arena ground mana");
        if (died) await PlayerDied(p, "arena ground", deathKind: InstanceProtocol.DeathKindDegen);
    }
}
