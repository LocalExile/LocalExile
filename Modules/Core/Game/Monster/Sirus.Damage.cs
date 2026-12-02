using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

static partial class Sirus
{
    internal static DamagePacket Dot(Player c, int effect, bool minion)
    {
        var packet = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            double dps = Stat(c, effect, 84, global::Stat.Of("base_" + type.ToString().ToLowerInvariant() + "_damage_to_deal_per_minute")) / 60d;
            if (dps > 0) packet = packet.Add(type, new(dps, dps));
        }
        double penalty = minion ? Math.Max(0, 1 + Stat(c, effect, 84,
            global::Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d) : 1;
        // Conversion affects hits only; the stat set already specifies each degeneration type.
        return packet.Scale(penalty);
    }

    internal sealed partial class Fight
    {
        DamagePacket Ground(Player c, (int X, int Y) at, bool minion, double now)
        {
            var packet = DamagePacket.Empty;
            if (storms.Any(s => Distance(at, s.Monster.Walk.Position(now)) < 38)) packet = packet.Add(Dot(c, minion ? 10981 : 6833, minion));
            if (storms.Any(s => Distance(at, s.Monster.Walk.Position(now)) < 13)) packet = packet.Add(Dot(c, minion ? 10982 : 6834, minion));
            if (quads.Any(q => now >= q.From && Enumerable.Range(0, 4).Any(i =>
                KitavaActTen.LineDistance(at, q.At, (q.At.X + (int)(Math.Cos(q.Angle + (now - q.From) * .32 + i * Math.PI / 2) * 80),
                    q.At.Y + (int)(Math.Sin(q.Angle + (now - q.From) * .32 + i * Math.PI / 2) * 80))) < 3)))
                packet = packet.Add(Dot(c, 10973, minion));
            if (patches.Any(g => Distance(at, g.At) <= g.Radius)) packet = packet.Add(Dot(c, 10945, minion));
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
                var immune = PlayerImmunities(p);
                double shieldBefore = p.EnergyShield.Current;
                uint lifeBefore = p.PlayerLife;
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
                        * PlayerFinalOverTimeTakenFactor(p, Get, p.FlaskEffects.AnyLife);
                    double earned = e.DotCarry[slot];
                    if (raw[type].Min > 0 && !immune.Contains(type))
                        earned += raw[type].Min * Math.Max(0, 1 - resistance / 100d)
                            * GuardDamageOverTime(p, type).Seconds(now - seconds, now) * factor;
                    int damage = (int)Math.Min(int.MaxValue, Math.Floor(earned)); e.DotCarry[slot] = earned - damage;
                    lifeDamage += type == DamageType.Chaos
                        ? DamagePlayerChaosOverTime(p, damage, now, stats)
                        : DamagePlayerNonChaosOverTime(p, type, damage, now, Get);
                }
                uint lifeAfter = VaalImmortalCallLife(p, (uint)Math.Max(0, (long)p.PlayerLife - lifeDamage), now);
                RecordRechargeLifeDamage(p, (long)p.PlayerLife - lifeAfter, now, stats);
                p.PlayerLife = lifeAfter;
                shieldChanged = p.EnergyShield.Current != shieldBefore;
                manaChanged = manaBefore != p.PlayerMana;
                if (died = lifeBefore > 0 && p.PlayerLife == 0)
                { p.InvalidateIncomingHits(); RecordHardcoreDeath(p); }
                foreach (var g in p.Golems.All.Values.Concat(p.Reservations.Fighters.Values).Concat(p.Summons.Fighters.Values).ToArray())
                {
                    if (g.Monster.Dead || g.Monster.Invulnerable || g.Definition.Kind is "Agony" or "SkitterCold" or "SkitterLightning") continue;
                    var hit = Ground(p, g.Monster.Walk.Position(now), true, now);
                    int MinionStat(uint key) => g.Player.GetValueOrDefault(key);
                    bool elementalImmune = g.Definition.IsGolem && (MinionStat(global::Stat.GolemImmunityToElementalDamage) > 0
                        || g.Definition.Kind is "Flame" or "Ice" or "Lightning" && MinionStat(global::Stat.ElementalGolemImmunityToElementalDamage) > 0);
                    double total = 0, elemental = 0;
                    foreach (var type in DamageTypes.ConversionOrder)
                    {
                        if (elementalImmune && DamageTypes.IsElemental(type)) continue;
                        var res = MonsterHitResistance(g.Monster, type, default);
                        double taken = DamageModel.Mitigate(hit[type].Min, res.Value, res.Maximum);
                        total += taken;
                        if (DamageTypes.IsElemental(type)) elemental += taken;
                    }
                    var key = (p, g.Id);
                    var previous = carry.GetValueOrDefault(key);
                    var next = previous.Shielded.Apply(g.Monster, shielded, elemental, out int damage, out bool healed);
                    double exactChaos = previous.BypassingChaos + bypassingChaos;
                    int chaosDamage = (int)Math.Min(int.MaxValue, Math.Floor(exactChaos));
                    carry[key] = (next, exactChaos - chaosDamage);
                    uint previousShield = g.ShieldPool.Current;
                    long loss = g.ShieldPool.Damage(damage, bypass: false, now)
                        + (long)g.ShieldPool.Damage(chaosDamage, bypass: true, now);
                    bool minionShieldChanged = previousShield != g.ShieldPool.Current;
                    if (minionShieldChanged) PublishEnergyShieldLocked(p, g);
                    g.Monster.Life = (uint)Math.Max(0, (long)g.Monster.Life - loss);
                    if (loss > 0 || healed) p.Minions.OutputQueue.Add(new([], "Sirus ground changes minion life", g.Id, g.Monster, PlayerMinions.OutputKind.Life,
                        DeathKind: DotDeathKind(g.Monster, g.Monster.Life)));
                    if (g.Monster.Life == 0) GolemDieLocked(p, g, now);
                }
                return lifeBefore == p.PlayerLife ? null : InstanceProtocol.LifeUpdate(p.Id, p.PlayerLife, p.PlayerReservedLife,
                    u2c: p.PlayerLife == 0 ? InstanceProtocol.DeathKindDegen : InstanceProtocol.DeathKindNormal);
            });
            if (shieldChanged) await SendPlayerEnergyShield(p);
            if (manaChanged) await SendPlayerMana(p, "[Sirus] ground mana");
            if (died) await PlayerDied(p, "[Sirus] ground damage", deathKind: InstanceProtocol.DeathKindDegen);
        }
    }
}
