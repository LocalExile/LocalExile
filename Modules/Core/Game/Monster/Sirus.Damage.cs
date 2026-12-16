using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

static partial class Sirus
{
    internal static DamagePacket Dot(Player c, int effect, bool minion)
    {
        byte level = (byte)LevelFor(c);
        var packet = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            double dps = Stat(c, effect, level, global::Stat.Of("base_" + type.ToString().ToLowerInvariant() + "_damage_to_deal_per_minute")) / 60d;
            if (dps > 0) packet = packet.Add(type, new(dps, dps));
        }
        double penalty = minion ? Math.Max(0, 1 + Stat(c, effect, level,
            global::Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d) : 1;
        // Conversion affects hits only; the stat set already specifies each degeneration type.
        return packet.Scale(penalty);
    }

    // BuffDefinitions 1449 lists the recovery locks and three maximum resistances.
    // GrantedEffects 10940 supplies the resistance penalty. Ground applies the actual damage separately.
    const ushort MeteorGroundBuff = 1449;
    static readonly Dictionary<uint, int> DesolationStats = new()
    {
        [global::Stat.BaseMaximumFireDamageResistancePct] = -10,
        [global::Stat.BaseMaximumChaosDamageResistancePct] = -10,
        [global::Stat.BaseMaximumLightningDamageResistancePct] = -10,
        [global::Stat.CannotRecoverLife] = 1,
        [global::Stat.NoEnergyShieldRecovery] = 1,
    };
    static void SetDesolation(Player p, Exposure e, bool active)
    {
        if (e.Desolated == active) return;
        e.Desolated = active;
        if (active)
        {
            const uint penalty = unchecked((uint)-10);
            p.Area.SetStatBuff(new(p.Id), e, DesolationStats);
            p.Area.Buffs.Set(p.Id, new(MeteorGroundBuff, p.Id, Values: [0, 0, 0, 0, penalty, penalty, penalty, 1, 1]));
        }
        else
        {
            p.Area.RemoveStatBuff(new(p.Id), e);
            p.Area.Buffs.Clear(p.Id, MeteorGroundBuff, p.Id);
        }
    }

    internal sealed partial class Fight
    {
        DamagePacket Ground(Player c, (int X, int Y) at, bool minion, double now)
        {
            var packet = DamagePacket.Empty;
            if (storms.Any(s => Distance(at, s.Monster.Walk.Position(now)) < s.Radius(now))) packet = packet.Add(Dot(c, minion ? 10981 : 6833, minion));
            if (storms.Any(s => Distance(at, s.Monster.Walk.Position(now)) < 13 * s.Radius(now) / 38)) packet = packet.Add(Dot(c, minion ? 10982 : 6834, minion));
            // The rotating arms turn about the core at `q.Pivot`, where the four clones converged (`OrionBeamBomb`
            // attaches `SleepableBeamEffect` to `+0x130` and rotates `OrionBeamBomb.ot` there).
            if (quads.Any(q => now >= q.From && now < q.Until && Enumerable.Range(0, q.Arms).Any(i =>
                KitavaActTen.LineDistance(at, q.Pivot, (q.Pivot.X + (int)(Math.Cos(q.Angle + (now - q.From) * QuadSpin + i * Math.Tau / q.Arms) * 80),
                    q.Pivot.Y + (int)(Math.Sin(q.Angle + (now - q.From) * QuadSpin + i * Math.Tau / q.Arms) * 80))) < 3)))
                packet = packet.Add(Dot(c, Uber(c) ? 10974 : 10973, minion));
            var burn = patches.FirstOrDefault(g => g.Covers(at, now));
            if (burn is not null) packet = packet.Add(Dot(c, burn.Effect, minion));
            return packet;
        }

        async Task GroundDamage(Player p, double now, double seconds)
        {
            bool died = false, shieldChanged = false, manaChanged = false;
            await SendWorldRecord(p, p.Id, [], null, atGate: () =>
            {
                if (stopped || !CurrentGameWork || p.Closed || p.LeavingArea || p.Paused) return null;
                var e = Exposures.GetValue(p, _ => new());
                var stats = CharacterPlayerStats(p);
                int Get(uint key) => stats.GetValueOrDefault(key);
                var raw = p.PlayerLife == 0 || p.Immune || Get(global::Stat.BaseCannotBeDamaged) > 0 || InGracePeriod(p)
                    ? DamagePacket.Empty
                    : PlayerDamageTaken.ShiftOverTime(Ground(p, p.Walk.Position(now), false, now), Get);
                SetDesolation(p, e, p.PlayerLife > 0 && !InGracePeriod(p) && patches.Any(g => g.Covers(p.Walk.Position(now), now)));
                var immune = PlayerImmunities(p);
                if (raw[DamageType.Fire].Min > 0 && !immune.Contains(DamageType.Fire))
                    p.TakingHazardFireUntil = Math.Max(p.TakingHazardFireUntil, now + seconds * 1.5);
                double shieldBefore = p.EnergyShield.Current;
                uint lifeBefore = p.PlayerLife;
                uint reservedBefore = p.PlayerReservedLife;
                uint manaBefore = p.PlayerMana;
                int lifeDamage = 0;
                foreach (var type in DamageTypes.ConversionOrder)
                {
                    int slot = (int)type;
                    double resistance = type == DamageType.Physical ? PlayerDamageReduction(p, stats).Physical
                        : Math.Min(Resistance(p, type) + (type == DamageType.Chaos
                            ? Get(global::Stat.AdditionalChaosResistanceAgainstDamageOverTimePct) : 0), MaxResistance(p, type));
                    int conditional = type == DamageType.Physical && p.Walk.Moving(now)
                        ? Get(global::Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving)
                        : type == DamageType.Chaos && p.InCausticCloud
                            ? Get(global::Stat.ChaosDamageTakenOverTimePlusPctWhileInCausticCloud) : 0;
                    double factor = PlayerAilmentDamageTakenFactor(p, now, Get(global::Stat.BaseDamageTakenPlusPct)
                        + Get(global::Stat.DegenEffectPlusPct) + conditional
                        + Get(global::Stat.Of(type.ToString().ToLowerInvariant() + "_damage_taken_+%")))
                        * PlayerFinalOverTimeTakenFactor(p, Get, p.FlaskEffects.CategoriesAt(now).Life);
                    double earned = e.DotCarry[slot];
                    if (raw[type].Min > 0 && !immune.Contains(type))
                        earned += raw[type].Min * Math.Max(0, 1 - resistance / 100d)
                            * GuardDamageOverTime(p, type).Seconds(now - seconds, now) * factor;
                    int damage = (int)Math.Min(int.MaxValue, Math.Floor(earned)); e.DotCarry[slot] = earned - damage;
                    lifeDamage += type == DamageType.Chaos
                        ? DamagePlayerChaosOverTime(p, damage, now, stats)
                        : DamagePlayerNonChaosOverTime(p, type, damage, now, Get);
                }
                lifeDamage = PlayerDamageTaken.ApplyDissolutionLifeDamage(p, lifeDamage, now, stats);
                uint lifeAfter = VaalImmortalCallLife(p, (uint)Math.Max(0, (long)p.PlayerLife - lifeDamage), now);
                RecordRechargeLifeDamage(p, (long)p.PlayerLife - lifeAfter, now, stats);
                p.PlayerLife = lifeAfter;
                shieldChanged = p.EnergyShield.Current != shieldBefore;
                manaChanged = manaBefore != p.PlayerMana;
                if (died = lifeBefore > 0 && p.PlayerLife == 0)
                { p.InvalidateIncomingHits(); RecordHardcoreDeath(p); }
                foreach (var g in p.Golems.All.Values.Concat(p.Reservations.Fighters.Values).Concat(p.Summons.Fighters.Values).ToArray())
                {
                    if (g.Monster.Dead || GolemIgnoresDots(g)
                        || g.Monster.Effects[global::Stat.BaseCannotBeDamaged] != 0) continue;
                    var hit = PlayerDamageTaken.ShiftMonsterDot(g.Monster.Effects, Ground(p, g.Monster.Walk.Position(now), true, now));
                    if (hit.IsZero) continue;
                    bool elementalImmune = GolemElementalImmune(g);
                    double damageSeconds = seconds * GolemSupportDamageTaken(p, g, now)
                        * MinionLinkDamageTaken(p, g, Math.BitDecrement(now));
                    bool chaosBypasses = GolemChaosBypassesEnergyShield(g);
                    bool elementalHeals = g.Monster.Effects[global::Stat.BaseElementalDamageHeals] != 0;
                    var key = (p, g.Id);
                    if (!carry.TryGetValue(key, out var slots)) carry[key] = slots = new double[5];
                    uint previousShield = g.ShieldPool.Current;
                    long loss = 0;
                    bool healed = false;
                    foreach (var (type, range) in hit.Components)
                    {
                        if (g.Monster.Effects.IsImmuneTo(type) || elementalImmune && DamageTypes.IsElemental(type)) continue;
                        double taken = range.Min * damageSeconds;
                        if (type == DamageType.Physical)
                            taken *= (100 - g.Monster.Effects.PhysicalReduction) / 100d;
                        else
                        {
                            var res = MonsterHitResistance(g.Monster, type, default, now);
                            taken = DamageModel.Mitigate(taken, res.Value, res.Maximum);
                        }
                        int slot = (int)type;
                        double exact = slots[slot] + taken;
                        double whole = Math.Floor(exact);
                        slots[slot] = exact - whole;
                        int amount = (int)Math.Min(int.MaxValue, whole);
                        if (amount <= 0) continue;
                        if (elementalHeals && DamageTypes.IsElemental(type))
                        {
                            healed |= RecoverMinionElementalDamageAsLife(g.Monster, amount);
                            continue;
                        }
                        loss += g.ShieldPool.Damage(amount, bypass: type == DamageType.Chaos && chaosBypasses, now);
                    }
                    bool minionShieldChanged = previousShield != g.ShieldPool.Current;
                    if (minionShieldChanged) PublishEnergyShieldLocked(p, g);
                    g.Monster.Life = (uint)Math.Max(0, (long)g.Monster.Life - loss);
                    if (loss > 0) MinionHeldAtOneLife(p, g, now);
                    if (loss > 0 || healed) p.Minions.OutputQueue.Add(new([], "Sirus ground changes minion life", g.Id, g.Monster, PlayerMinions.OutputKind.Life,
                        DeathKind: DotDeathKind(g.Monster, g.Monster.Life)));
                    if (g.Monster.Life == 0)
                    {
                        carry.Remove(key);
                        GolemDieLocked(p, g, now);
                    }
                }
                return lifeBefore == p.PlayerLife && reservedBefore == p.PlayerReservedLife
                    ? null
                    : PlayerLifeUpdate(p, InstanceProtocol.DeathKindDegen);
            });
            if (shieldChanged) await SendPlayerEnergyShield(p);
            if (manaChanged) await SendPlayerMana(p, "[Sirus] ground mana");
            if (died)
            {
                await RemoveExposure(p);
                await PlayerDied(p, "[Sirus] ground damage", deathKind: InstanceProtocol.DeathKindDegen);
            }
        }
    }
}
