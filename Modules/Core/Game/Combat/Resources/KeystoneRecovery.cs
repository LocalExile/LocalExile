using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed class KeystoneRecoveryState
    {
        public double LifeInterruptedAt = double.NegativeInfinity;
        public double LifeRechargeBeganAt = double.NegativeInfinity;
        public double ShieldLossCarry;
        public double KitavaNextAt = double.NegativeInfinity;
    }

    static readonly Store<Player, KeystoneRecoveryState> KeystoneRecovery = new();

    static void ApplyRecoveryKeystoneStats(Dictionary<uint, int> stats)
    {
        if (stats.GetValueOrDefault(Stat.KeystoneEternalYouth) != 0)
            stats[Stat.CannotRechargeEnergyShield] = 1;
        if (stats.GetValueOrDefault(Stat.KeystoneSoulTether) != 0)
            stats[Stat.NoEnergyShieldRechargeOrRegeneration] = 1;
        if (stats.GetValueOrDefault(Stat.KeystoneFocusedRage) != 0)
        {
            if (stats.GetValueOrDefault(Stat.NoManaRegeneration) == 0)
                stats.TryAdd(Stat.Regenerate1RagePerXManaRegeneration, 25);
            stats[Stat.NoManaRegeneration] = 1;
        }
    }

    static int ChainbreakerRageCost(Func<uint, int> get)
    {
        return get(Stat.KeystoneFocusedRage) != 0 && get(Stat.NoCost) == 0 && get(Stat.VirtualNoCost) == 0
            && get(Stat.SkillNoCostOrReservation) == 0 ? 3 : 0;
    }

    static double LifeRegenerationKeystoneFactor(Func<uint, int> get) =>
        get(Stat.KeystoneEternalYouth) != 0 && !PanelStats.ZealotsOath(get) ? .5 : 1;

    static void InitializePlayerEnergyShield(Player player)
    {
        bool ambition = PlayerStat(player, Stat.KeystoneSoulTether) != 0;
        player.EnergyShield.SetMaximum(player.Pools.EnergyShield, refill: !ambition);
        if (ambition) player.EnergyShield.Empty();
        KeystoneRecovery.Remove(player);
    }

    public static void RefillPlayerEnergyShield(Player player) =>
        player.EnergyShield.SetMaximum(player.Pools.EnergyShield, refill: PlayerStat(player, Stat.KeystoneSoulTether) == 0);

    internal static void RecordRechargeLifeDamage(Player player, long lifeDamage, double at, IReadOnlyDictionary<uint, int> stats)
    {
        if (lifeDamage <= 0 || stats.GetValueOrDefault(Stat.KeystoneEternalYouth) == 0) return;
        var state = KeystoneRecovery.GetOrCreateValue(player);
        if (stats.GetValueOrDefault(Stat.KeystoneWickedWard) != 0
            && at >= state.LifeRechargeBeganAt && at < state.LifeRechargeBeganAt + 4) return;
        state.LifeInterruptedAt = Math.Max(at, state.LifeInterruptedAt);
        state.LifeRechargeBeganAt = double.NegativeInfinity;
    }

    /// <summary>Advance the keystones on the same time interval as the resource writer.</summary>
    public static double AdvanceKeystoneRecovery(Player player, double from, double now, bool needsLife, Func<uint, int> get)
    {
        bool youth = get(Stat.KeystoneEternalYouth) != 0, ambition = get(Stat.KeystoneSoulTether) != 0,
            kitava = get(Stat.KeystoneDiscipleOfKitava) != 0;
        if (!youth && !ambition && !kitava)
        {
            KeystoneRecovery.Remove(player);
            return 0;
        }

        var state = KeystoneRecovery.GetOrCreateValue(player);
        // Disciple of Kitava (Kitava's Teachings): every second, consume a nearby corpse to recover 5% of Life and Mana.
        if (kitava && player.PlayerLife > 0 && !InTown(player) && now >= state.KitavaNextAt)
        {
            var here = player.Walk.Position(now);
            uint corpseId = 0;
            SpawnedMonster? nearest = null;
            double best = double.PositiveInfinity;
            foreach (var (id, m) in player.Area.MonstersNear(here, 60))
            {
                if (m.Ailments.Shattered || !IsCorpse(m)) continue;
                double d = Dist(here, m.Walk.Position(now));
                if (d < best) { best = d; corpseId = id; nearest = m; }
            }
            if (nearest is not null && player.Area.Monsters.Remove(corpseId))
            {
                nearest.CorpseConsumed = true;
                NoteCorpseConsumedLocked(player, nearest);
                player.RecentEvents.Record(StatConditions.ConsumedCorpse, now);
                player.Instance?.World.MonsterOrigins.TryRemove(corpseId, out _);
                if (player.Area.Owned)
                    player.Area.Delta.Add(corpseId, InstanceProtocol.RemoveObject(corpseId),
                        "Disciple of Kitava consumed corpse", AreaDelta.Kind.Remove);
                else
                    player.Area.Objects.RecordDirect(corpseId, InstanceProtocol.RemoveObject(corpseId),
                        AreaDelta.Kind.Remove, player, "Disciple of Kitava consumed corpse");
                var leech = LeechOf(player);
                if (!LifeRecovery.NonLeechBlocked(get))
                {
                    uint beforeLife = player.PlayerLife;
                    double lifeGain = player.PlayerMaxLife * 0.05;
                    player.PlayerLife = PetrifiedBlood.RecoverLife(player, beforeLife, lifeGain, ref leech.LifeInstantCarry, minimum: 1);
                    leech.InstantLifeChanged |= beforeLife != player.PlayerLife;
                }
                uint beforeMana = player.PlayerMana;
                double manaGain = player.Pools.Mana * 0.05;
                player.PlayerMana = RecoveryPool.Advance(beforeMana, (uint)UnreservedMana(player), manaGain, ref leech.ManaInstantCarry);
                leech.InstantManaChanged |= beforeMana != player.PlayerMana;
                state.KitavaNextAt = now + 1.0;
            }
            else state.KitavaNextAt = now + 0.5;
        }
        else if (!kitava) state.KitavaNextAt = double.NegativeInfinity;
        if (ambition && player.EnergyShield.Current > 0 && now > from)
            player.EnergyShield.Lose(player.EnergyShield.Maximum * .05 * (now - from), ref state.ShieldLossCarry);
        else
            state.ShieldLossCarry = 0;

        if (!youth) state.LifeInterruptedAt = double.NegativeInfinity;
        if (!youth || !needsLife || LifeRecovery.NonLeechBlocked(get) || get(Stat.CannotRecoverLife) != 0)
        {
            state.LifeRechargeBeganAt = double.NegativeInfinity;
            return 0;
        }

        double rechargeAt = EnergyShield.NotDelayed(get) ? from : state.LifeInterruptedAt + EnergyShield.Delay(get);
        double start = Math.Max(from, rechargeAt);
        if (now <= start) return 0;
        double rate = EnergyShield.BaseRechargePerMinute(player.PlayerMaxLife, get)
            * Math.Max(0, 1 + get(Stat.LifeRecoveryRatePlusPct) / 100d)
            * PanelStats.MapRecoveryMultiplier(get);
        if (rate > 0 && !double.IsFinite(state.LifeRechargeBeganAt)) state.LifeRechargeBeganAt = start;
        return rate * (now - start) / 60;
    }
}
