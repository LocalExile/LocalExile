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
        /// <summary>`BuffDefinitions` 1449 `atlas_orion_meteor_ground` — "Desolation of the Awakener". The client
        /// draws `GroundEffects` 159 (`meteor_ground.ao`, `loop`) from this buff, and its granted stats are the
        /// reduced maximum fire/chaos/lightning resistance plus "cannot Recover Life".</summary>
        const ushort MeteorGroundBuff = 1449;
        DamagePacket Ground(Player c, (int X, int Y) at, bool minion, double now)
        {
            var packet = DamagePacket.Empty;
            if (storms.Any(s => Distance(at, s.Monster.Walk.Position(now)) < 38)) packet = packet.Add(Dot(c, minion ? 10981 : 6833, minion));
            if (storms.Any(s => Distance(at, s.Monster.Walk.Position(now)) < 13)) packet = packet.Add(Dot(c, minion ? 10982 : 6834, minion));
            // The rotating arms turn about him where he is now, not about the cell he cast from: the client's beams
            // hang off his own hand bones and travel with him, so a fixed pivot made the damage stand where he used to
            // be. The arm count is the quad's own (four, six on Uber) — this had it hard-coded to four, so Uber's last
            // two arms carried no degeneration at all (live 2026-12-06).
            var pivot = Position(now);
            if (quads.Any(q => now >= q.From && Enumerable.Range(0, q.Arms).Any(i =>
                KitavaActTen.LineDistance(at, pivot, (pivot.X + (int)(Math.Cos(q.Angle + (now - q.From) * QuadSpin + i * Math.Tau / q.Arms) * 80),
                    pivot.Y + (int)(Math.Sin(q.Angle + (now - q.From) * QuadSpin + i * Math.Tau / q.Arms) * 80))) < 3)))
                packet = packet.Add(Dot(c, 10973, minion));
            // The patch carries the row that placed it, so the burn is read from that row and not from a fixed
            // `10945`: that is the permanent ground (`infinite_skill_effect_duration`), while the apparition's
            // meteors leave `10946` (`base_skill_effect_duration` 6000). Reading 10945 for both made the timed
            // ground hit like the permanent one for as long as it stood.
            var burn = patches.FirstOrDefault(g => Distance(at, g.At) <= g.Radius);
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
                // Our Sirus mechanics stay: the god-mode debug switch and the "Desolation of the Awakener" ground
                // debuff. Upstream's generic over-time shift (a stat moves one damage type to another) is applied on
                // top of the ground packet: it is orthogonal to what the ground does, so both hold.
                var raw = p.PlayerLife == 0 || p.Immune || DebugControls.PlayerGod || Get(global::Stat.BaseCannotBeDamaged) > 0 || InGracePeriod(p)
                    ? DamagePacket.Empty
                    : PlayerDamageTaken.ShiftOverTime(Ground(p, p.Walk.Position(now), false, now), Get);
                // "Desolation of the Awakener": `BuffDefinitions` 1449 is what the client hangs `GroundEffects` 159
                // (`meteor_ground.ao`, `loop`) off, so standing in the ground fire is a debuff on the player rather
                // than a free-floating object. Its granted stats are the reduced maximum resistances and the
                // no-recovery rule, so the buff has to be present or the fire is neither drawn nor debuffed.
                // Refreshed every tick while standing in it and dropped the tick the player steps out.
                if (patches.Any(g => Distance(p.Walk.Position(now), g.At) <= g.Radius))
                    p.Area.Buffs.Set(p.Id, new(MeteorGroundBuff, p.Id, U68: Buff.Seconds(1)));
                else p.Area.Buffs.Clear(p.Id, MeteorGroundBuff);
                var immune = PlayerImmunities(p);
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
                    var hit = Ground(p, g.Monster.Walk.Position(now), true, now);
                    bool elementalImmune = GolemElementalImmune(g);
                    double damageSeconds = seconds * GolemSupportDamageTaken(p, g, now)
                        * MinionLinkDamageTaken(p, g, Math.BitDecrement(now));
                    double shielded = 0, elemental = 0, bypassingChaos = 0;
                    bool chaosBypasses = g.Monster.Effects[global::Stat.ChaosDamageDoesNotBypassEnergyShield] == 0
                        && g.Monster.Effects[global::Stat.VirtualChaosDamageDoesNotBypassEnergyShield] == 0;
                    foreach (var type in DamageTypes.ConversionOrder)
                    {
                        if (elementalImmune && DamageTypes.IsElemental(type)) continue;
                        double taken = hit[type].Min * damageSeconds;
                        if (type == DamageType.Physical)
                            taken *= (100 - g.Monster.Effects.PhysicalReduction) / 100d;
                        else
                        {
                            var res = MonsterHitResistance(g.Monster, type, default, now);
                            taken = DamageModel.Mitigate(taken, res.Value, res.Maximum);
                        }
                        if (type == DamageType.Chaos && chaosBypasses) bypassingChaos += taken;
                        else shielded += taken;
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
                    if (loss > 0) MinionHeldAtOneLife(p, g, now);
                    if (loss > 0 || healed) p.Minions.OutputQueue.Add(new([], "Sirus ground changes minion life", g.Id, g.Monster, PlayerMinions.OutputKind.Life,
                        DeathKind: DotDeathKind(g.Monster, g.Monster.Life)));
                    if (g.Monster.Life == 0) GolemDieLocked(p, g, now);
                }
                return lifeBefore == p.PlayerLife && reservedBefore == p.PlayerReservedLife
                    ? null
                    : InstanceProtocol.LifeUpdate(p.Id, p.PlayerLife, p.PlayerReservedLife,
                        u2c: p.PlayerLife == 0 ? InstanceProtocol.DeathKindDegen : InstanceProtocol.DeathKindNormal);
            });
            if (shieldChanged) await SendPlayerEnergyShield(p);
            if (manaChanged) await SendPlayerMana(p, "[Sirus] ground mana");
            if (died) await PlayerDied(p, "[Sirus] ground damage", deathKind: InstanceProtocol.DeathKindDegen);
        }
    }
}
