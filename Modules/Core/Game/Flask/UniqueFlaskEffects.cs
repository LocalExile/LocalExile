using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int FlaskNearbyRadius = 30;
    const uint FlaskShockHolder = 0x4653_484B; // 'FSHK'

    sealed class DivinationBuffState
    {
        public GameArea? Area;
        public UtilityFlasks.DivinationBuffEntry? Active;
        public double Until;
        public ushort Tag;
    }

    sealed class FlaskUniqueResourceState
    {
        public GameArea? Area;
        public readonly List<(double Until, double RatePerSecond)> ZerphiInstances = [];
        public readonly List<(double Until, double RatePerSecond)> CoruscatingInstances = [];
        public double VaalSoulCarry;
        public double VaalSoulThrough = double.NegativeInfinity;
        public int DegradingElapsed = -1;
        public bool PendingVaalSoulsPublish;
        public uint SelfShockItemId;
        public long SelfShockActivation = -1;
        public bool SelfShockAvoided;

        public void Reset(GameArea? area)
        {
            Area = area;
            ZerphiInstances.Clear();
            CoruscatingInstances.Clear();
            VaalSoulCarry = 0;
            VaalSoulThrough = double.NegativeInfinity;
            DegradingElapsed = -1;
            PendingVaalSoulsPublish = false;
            SelfShockItemId = 0;
            SelfShockActivation = -1;
            SelfShockAvoided = false;
        }
    }

    static readonly RuleTable<Player, DivinationBuffState> DivinationBuffStates = new();
    static readonly RuleTable<Player, FlaskUniqueResourceState> FlaskUniqueResources = new();

    internal static void ForgetUniqueFlaskEffects(Player player)
    {
        DivinationBuffStates.Remove(player);
        FlaskUniqueResources.Remove(player);
    }

    internal static void ClearZerphiOnHitLocked(Player player)
    {
        if (FlaskUniqueResources.TryGetValue(player, out var res))
            res.ZerphiInstances.Clear();
    }

    static FlaskUniqueResourceState UniqueFlaskResourcesFor(Player player)
    {
        var res = FlaskUniqueResources.GetOrCreateValue(player);
        if (!ReferenceEquals(res.Area, player.Area)) res.Reset(player.Area);
        return res;
    }

    /// <summary>On-use combat and pool side effects for both utility and recovery flasks:
    /// area knockback &amp; flee (Lion's Roar), Coruscating Elixir's life removal to ES regen,
    /// and Foulborn Divination Buff.</summary>
    internal static bool ApplyFlaskOnUseEffectsLocked(Player player, IReadOnlyDictionary<uint, int> local,
        Func<uint, int> character, double now)
    {
        bool statChanged = false;

        int areaKnockback = local.GetValueOrDefault(Stat.LocalFlaskUseCausesAreaKnockback);
        int fleeChance = local.GetValueOrDefault(Stat.LocalFlaskUseCausesMonsterFleeChancePct);

        if (areaKnockback != 0 || fleeChance > 0)
        {
            var at = player.Walk.Position(now);
            var random = AreaRng(player);
            double kbCells = KnockbackMinimumMetres * CellsPerMetre * Math.Max(0, 1 + character(KnockbackDistanceStat) / 100d);
            bool reversed = character(KnockbackReversedStat) != 0;
            bool cannotKnockback = character(Stat.CannotKnockback) != 0;
            foreach (var (_, m) in player.Area.MonstersNear(at, FlaskNearbyRadius))
            {
                var pos = m.Walk.Position(now);
                if (!m.Hostile || m.Dead || m.Life == 0 || Dist(at, pos) > FlaskNearbyRadius) continue;
                if (areaKnockback != 0 && !cannotKnockback && KnockbackAllowed(m, now))
                {
                    int size = Math.Max(0, LivingCollision.Size(m));
                    int minSep = reversed ? Math.Max(1, LivingCollision.PlayerSize + size + 1) : 0;
                    if (KnockbackDestination(at, pos, kbCells,
                        (x, y) => player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y)),
                        reversed: reversed, minSeparation: minSep) is { } dest)
                    {
                        KnockbackCommitLocked(m, dest, now);
                    }
                }
                if (fleeChance > 0 && !m.Fleeing
                    && MonsterFlee.Rolls(fleeChance, m.Effects[Stat.MonsterChanceToNotFleePct], random))
                {
                    m.FleeTo = MonsterFlee.Point(pos, at, m.Walk.Floor, random);
                    m.Fleeing = m.FleeTo is not null;
                }
            }
        }

        if (local.GetValueOrDefault(Stat.LocalUniqueRemoveLifeAndRegenEsFromRemovedLife) != 0 && player.PlayerLife > 1)
        {
            uint removed = player.PlayerLife - 1;
            player.PlayerLife = 1;
            TrimLeechLocked(player);
            Automation(player).Packets.Add(new([], "0x01b1 player life 1 (Coruscating Elixir)", FlaskOutputPool.Life));
            int ms = local.GetValueOrDefault(Stat.LocalUniqueRegenEsFromRemovedLifeDurationMs);
            double duration = Math.Max(0.1, ms > 0 ? ms / 1000.0 : 2.0);
            var res = UniqueFlaskResourcesFor(player);
            res.CoruscatingInstances.Add((now + duration, removed / duration));
            statChanged = true;
        }

        if (local.GetValueOrDefault(Stat.DivinationBuffOnFlaskUsedDurationCs) is > 0 and var cs)
        {
            var catalog = UtilityFlasks.DivinationBuffCatalog();
            if (catalog.Length > 0)
            {
                var chosen = catalog[AreaRng(player).Next(catalog.Length)];
                var div = DivinationBuffStates.GetOrCreateValue(player);
                if (ReferenceEquals(div.Area, player.Area) && div.Active is { } prev && div.Tag != 0)
                    player.Area.Buffs.Clear(player.Id, prev.BuffRow, player.Id, tag: div.Tag);
                double seconds = cs / 100.0;
                div.Area = player.Area;
                div.Active = chosen;
                div.Until = now + seconds;
                div.Tag = player.NextBuff++;
                player.Area.Buffs.Set(player.Id, new(chosen.BuffRow, player.Id, Tag: div.Tag, U68: Buff.Seconds(seconds)));
                MarkPlayerStats(player, PlayerStatStep.Sources);
                statChanged = true;
            }
        }
        return statChanged;
    }

    internal static bool ApplyVaalSoulsOnFlaskUseLocked(Player player, IReadOnlyDictionary<uint, int> local, int spent, double now)
    {
        int consumedSouls = local.GetValueOrDefault(Stat.LocalFlaskGainChargesConsumedAsVaalSoulsOnUse) != 0 ? Math.Max(0, spent) : 0;
        int flatSouls = Math.Max(0, local.GetValueOrDefault(Stat.LocalFlaskGainXVaalSoulsOnUse));
        int total = ActorScale.Saturate((long)consumedSouls + flatSouls);
        if (total <= 0 || player.VaalSoulsRetired || player.VaalPreventionUntil > VaalResourceTime(player)
            || VaalImmortalCallActive(player, now)
            || SoulGainPreventedByStats(CharacterPlayerStats(player)))
            return false;
        RefreshVaalSouls(player);
        int gained = 0;
        while (gained < total && player.VaalSouls.Gain()) gained++;
        return gained > 0;
    }

    // Vessel of Vinktar's held self-shock still obeys the chance to avoid Shock (poedb). Roll it once per flask
    // activation so a partial chance cannot flicker, and 100% avoidance lasts the whole effect.
    internal static void SyncFlaskSelfShockLocked(Player player, double now, Func<uint, int> get)
    {
        UtilityFlasks.Active? activeShock = null;
        foreach (var effect in player.UtilityFlaskEffects.All())
        {
            if (effect.Ends > now && effect.LocalStats?.GetValueOrDefault(Stat.LocalUniqueFlaskShockedDuringFlaskEffect) > 0)
                if (activeShock is null || effect.Ends > activeShock.Ends)
                    activeShock = effect;
        }
        if (activeShock is null)
        {
            if (FlaskUniqueResources.TryGetValue(player, out var ended))
            {
                ended.SelfShockItemId = 0;
                ended.SelfShockActivation = -1;
                ended.SelfShockAvoided = false;
            }
            player.ElementalAilments.HoldShock(FlaskShockHolder, 0, now, now, get);
            return;
        }
        var res = UniqueFlaskResourcesFor(player);
        if (res.SelfShockItemId != activeShock.ItemId || res.SelfShockActivation != activeShock.Activation)
        {
            res.SelfShockItemId = activeShock.ItemId;
            res.SelfShockActivation = activeShock.Activation;
            // The panel's avoid_shock_% row already carries base_avoid_shock_% and "chance to Avoid Elemental
            // Ailments" (PanelStats.Ailment), so the one stat is the whole chance.
            res.SelfShockAvoided = RandomRolls.Chance(get(Stat.AvoidShockPct), 100, AreaRng(player));
        }
        if (res.SelfShockAvoided)
            player.ElementalAilments.HoldShock(FlaskShockHolder, 0, now, now, get);
        else
            player.ElementalAilments.HoldShock(FlaskShockHolder, 50, activeShock.Ends, now, get);
    }

    internal static IEnumerable<UtilityFlasks.Source> DynamicUniqueFlaskSources(Player player, double now)
    {
        foreach (var effect in player.UtilityFlaskEffects.All())
        {
            if (effect.Ends <= now || effect.LocalStats is not { } local) continue;
            int baseSpeed = local.GetValueOrDefault(Stat.LocalAttackCastMovementSpeedPlusPctDuringFlaskEffect);
            int perSec = local.GetValueOrDefault(Stat.LocalAttackCastMovementSpeedPlusPctPerSecondDuringFlaskEffect);
            if (baseSpeed == 0 && perSec == 0) continue;
            int elapsed = Math.Max(0, (int)Math.Floor(Math.Min(now, Math.BitDecrement(effect.Ends)) - effect.Started));
            int raw = Math.Max(0, baseSpeed + elapsed * perSec);
            int scaled = UtilityFlasks.Scale(raw, effect.EffectPower);
            if (scaled == 0) continue;
            string group = $"mod degrading_speed_{effect.ItemId}";
            yield return new(group, Stat.AttackSpeedPlusPct, scaled);
            yield return new(group, Stat.BaseCastSpeedPlusPct, scaled);
            yield return new(group, Stat.BaseMovementVelocityPlusPct, scaled);
        }
    }

    static void AccrueVaalSoulIntervalLocked(Player player, FlaskUniqueResourceState res, double now,
        double perMin, double soulStart, double intervalEnd)
    {
        double from = double.IsFinite(res.VaalSoulThrough) ? Math.Max(res.VaalSoulThrough, soulStart) : soulStart;
        double through = Math.Min(now, intervalEnd);
        if (through > res.VaalSoulThrough) res.VaalSoulThrough = through;
        if (through > from && !player.VaalSoulsRetired && player.VaalPreventionUntil <= VaalResourceTime(player)
            && !VaalImmortalCallActive(player, now) && !SoulGainPreventedByStats(CharacterPlayerStats(player)))
        {
            res.VaalSoulCarry += perMin * (through - from) / 60.0;
            int whole = (int)Math.Floor(res.VaalSoulCarry + 1e-9);
            if (whole > 0)
            {
                res.VaalSoulCarry = Math.Max(0, res.VaalSoulCarry - whole);
                RefreshVaalSouls(player);
                bool gained = false;
                for (int i = 0; i < whole && player.VaalSouls.Gain(); i++) gained = true;
                if (gained) res.PendingVaalSoulsPublish = true;
            }
        }
    }

    internal static void AdvanceUtilityFlaskVaalSoulsLocked(Player player, double now, Func<UtilityFlasks.Active, bool> gone,
        out bool recompute)
    {
        recompute = false;
        if (InTown(player)) return;
        if (FlaskUniqueResources.TryGetValue(player, out var existingRes) && !ReferenceEquals(existingRes.Area, player.Area))
        {
            if (existingRes.DegradingElapsed >= 0) recompute = true;
            existingRes.Reset(player.Area);
        }
        if (!player.UtilityFlaskEffects.Any)
        {
            if (FlaskUniqueResources.TryGetValue(player, out var idleRes))
            {
                idleRes.VaalSoulCarry = 0;
                idleRes.VaalSoulThrough = double.NegativeInfinity;
            }
            return;
        }
        // Credit Vaal-soul flasks ending on this tick over [VaalSoulThrough, effect.Ends] before EndDue removes them.
        double endedRate = 0, endedStart = double.PositiveInfinity, endedEnd = 0;
        double activeRate = 0, activeStart = double.PositiveInfinity, activeEnd = 0;
        foreach (var effect in player.UtilityFlaskEffects.All())
        {
            if (gone(effect) || effect.LocalStats is not { } local) continue;
            int perMin = local.GetValueOrDefault(Stat.LocalFlaskVaalSoulsGainedPerMinuteDuringEffect);
            if (perMin <= 0) continue;
            if (effect.Ends <= now)
            {
                endedRate = Math.Max(endedRate, perMin);
                endedStart = Math.Min(endedStart, effect.Started);
                endedEnd = Math.Max(endedEnd, effect.Ends);
            }
            else
            {
                activeRate = Math.Max(activeRate, perMin);
                activeStart = Math.Min(activeStart, effect.Started);
                activeEnd = Math.Max(activeEnd, effect.Ends);
            }
        }
        if (endedRate > 0)
        {
            var res = UniqueFlaskResourcesFor(player);
            double combinedRate = activeRate > 0 ? Math.Max(endedRate, activeRate) : endedRate;
            double combinedStart = activeRate > 0 ? Math.Min(endedStart, activeStart) : endedStart;
            AccrueVaalSoulIntervalLocked(player, res, now, combinedRate, combinedStart, endedEnd);
        }
        if (activeRate > 0)
        {
            var res = UniqueFlaskResourcesFor(player);
            AccrueVaalSoulIntervalLocked(player, res, now, activeRate, activeStart, activeEnd);
        }
        else if (FlaskUniqueResources.TryGetValue(player, out var doneRes))
        {
            doneRes.VaalSoulCarry = 0;
            doneRes.VaalSoulThrough = double.NegativeInfinity;
        }
    }

    internal static void AdvanceUniqueUtilityFlaskEffectsLocked(Player player, double now, bool dead,
        out bool recompute)
    {
        recompute = false;

        bool staleArea = InTown(player);
        if (DivinationBuffStates.TryGetValue(player, out var div) && div.Active is { } activeDiv
            && (dead || staleArea || !ReferenceEquals(div.Area, player.Area) || now >= div.Until))
        {
            if (ReferenceEquals(div.Area, player.Area) && div.Tag != 0)
                player.Area.Buffs.Clear(player.Id, activeDiv.BuffRow, player.Id, tag: div.Tag);
            div.Area = null;
            div.Active = null;
            div.Until = 0;
            div.Tag = 0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
            recompute = true;
        }

        if (FlaskUniqueResources.TryGetValue(player, out var existingRes)
            && (staleArea || !ReferenceEquals(existingRes.Area, player.Area)))
        {
            if (existingRes.DegradingElapsed >= 0) recompute = true;
            existingRes.Reset(staleArea ? null : player.Area);
        }

        if (dead || staleArea)
        {
            if (FlaskUniqueResources.TryGetValue(player, out var res))
            {
                res.ZerphiInstances.Clear();
                res.CoruscatingInstances.Clear();
                res.VaalSoulCarry = 0;
                res.VaalSoulThrough = double.NegativeInfinity;
                res.DegradingElapsed = -1;
            }
            return;
        }

        if (player.UtilityFlaskEffects.Any)
        {
            int maxElapsed = -1;
            foreach (var effect in player.UtilityFlaskEffects.All())
            {
                if (effect.Ends <= now || effect.LocalStats is not { } local) continue;
                if (local.GetValueOrDefault(Stat.LocalAttackCastMovementSpeedPlusPctPerSecondDuringFlaskEffect) != 0)
                {
                    int elapsed = Math.Max(0, (int)Math.Floor(Math.Min(now, Math.BitDecrement(effect.Ends)) - effect.Started));
                    if (elapsed > maxElapsed) maxElapsed = elapsed;
                }
            }
            if (maxElapsed >= 0)
            {
                var res = UniqueFlaskResourcesFor(player);
                if (res.DegradingElapsed != maxElapsed)
                {
                    res.DegradingElapsed = maxElapsed;
                    recompute = true;
                }
            }
            else if (FlaskUniqueResources.TryGetValue(player, out var res) && res.DegradingElapsed >= 0)
            {
                res.DegradingElapsed = -1;
                recompute = true;
            }
        }
        else if (FlaskUniqueResources.TryGetValue(player, out var res) && res.DegradingElapsed >= 0)
        {
            res.DegradingElapsed = -1;
            recompute = true;
        }
    }

    internal static bool HasPendingUniqueFlaskEffects(Player player) =>
        !InTown(player) && DivinationBuffStates.TryGetValue(player, out var div)
        && div.Active is not null && ReferenceEquals(div.Area, player.Area);

    internal static bool ConsumePendingFlaskVaalSouls(Player player)
    {
        if (!FlaskUniqueResources.TryGetValue(player, out var res) || !res.PendingVaalSoulsPublish) return false;
        res.PendingVaalSoulsPublish = false;
        return true;
    }

    internal static void AddDivinationBuffStats(Player player, IDictionary<uint, int> stats, double now)
    {
        if (InTown(player) || !DivinationBuffStates.TryGetValue(player, out var div)
            || div.Active is not { } active || !ReferenceEquals(div.Area, player.Area))
            return;
        if (now >= div.Until) return;
        foreach (var (key, value) in active.Stats)
            stats[key] = ActorScale.Saturate((long)(stats.TryGetValue(key, out int cur) ? cur : 0) + value);
    }

    internal static void RecordZerphiManaSpentLocked(Player player, uint manaSpent, double now)
    {
        if (manaSpent == 0 || player.PlayerLife == 0 || InTown(player)) return;
        int bestPct = 0;
        if (player.FlaskEffects.Any)
        {
            Func<uint, int>? character = null;
            double? mapMult = null;
            foreach (var flask in ItemsOf(player).Items(PlayerInventories.Flask))
            {
                if (!player.FlaskEffects.IsActive(flask.Id, now)) continue;
                var local = ItemModStats.Local(flask.Item, ItemsFor(player).Mods);
                int raw = local.GetValueOrDefault(Stat.LocalFlaskLifeGainOnSkillUsePctManaCost);
                if (raw <= 0) continue;
                character ??= CharacterPlayerStats(player).GetValueOrDefault;
                mapMult ??= MapFlaskEffectMultiplier(player);
                var flaskChar = WithFlaskSlotEffect(player, (byte)flask.X, flask.Item, character);
                double effectPower = FlaskEffectScaling.Multiplier(flaskChar, player.Pools.Level,
                    local.GetValueOrDefault(Stat.LocalFlaskEffectPlusPct), finalMultiplier: mapMult.Value);
                bestPct = Math.Max(bestPct, UtilityFlasks.Scale(raw, effectPower));
            }
        }
        if (player.UtilityFlaskEffects.Any)
        {
            foreach (var effect in player.UtilityFlaskEffects.All())
            {
                if (effect.Ends <= now || effect.LocalStats is not { } local) continue;
                int raw = local.GetValueOrDefault(Stat.LocalFlaskLifeGainOnSkillUsePctManaCost);
                if (raw > 0) bestPct = Math.Max(bestPct, UtilityFlasks.Scale(raw, effect.EffectPower));
            }
        }
        if (bestPct <= 0) return;
        var res = UniqueFlaskResourcesFor(player);
        res.ZerphiInstances.Add((now + 4.0, manaSpent * (double)bestPct / 100.0 / 4.0));
    }

    internal static (double Life, double EnergyShield) AdvanceUniqueFlaskOverTimeRecovery(Player player, double from, double to,
        Func<uint, int> get)
    {
        if (to <= from || !FlaskUniqueResources.TryGetValue(player, out var res)) return default;
        if (InTown(player) || !ReferenceEquals(res.Area, player.Area))
        {
            res.ZerphiInstances.Clear();
            res.CoruscatingInstances.Clear();
            return default;
        }
        double life = 0, es = 0;
        if (res.ZerphiInstances.Count > 0)
        {
            bool blocked = LifeRecovery.NonLeechBlocked(get);
            double mult = blocked ? 0 : Math.Max(0, 1 + get(Stat.LifeRecoveryRatePlusPct) / 100.0) * PanelStats.MapRecoveryMultiplier(get);
            for (int i = res.ZerphiInstances.Count - 1; i >= 0; i--)
            {
                var inst = res.ZerphiInstances[i];
                double dt = Math.Min(to, inst.Until) - from;
                if (dt > 0 && mult > 0) life += inst.RatePerSecond * dt * mult;
                if (inst.Until <= to) res.ZerphiInstances.RemoveAt(i);
            }
        }
        if (res.CoruscatingInstances.Count > 0)
        {
            double mult = EnergyShield.RegenerationMultiplier(get);
            for (int i = res.CoruscatingInstances.Count - 1; i >= 0; i--)
            {
                var inst = res.CoruscatingInstances[i];
                double dt = Math.Min(to, inst.Until) - from;
                if (dt > 0 && mult > 0) es += inst.RatePerSecond * dt * mult;
                if (inst.Until <= to) res.CoruscatingInstances.RemoveAt(i);
            }
        }
        return (life, es);
    }

    internal sealed record FlaskCurseAura(string Effect, int Level, int Radius, IReadOnlyDictionary<uint, int> Stats);

    internal static bool HasFlaskNearbyShock(Player player, IReadOnlyDictionary<uint, int>? playerStats, double now) =>
        playerStats is not null && !UtilityFlasksDisabled(player, playerStats)
        && player.UtilityFlaskEffects.HasActiveLocalStat(Stat.LocalUniqueFlaskShockNearbyEnemiesDuringFlaskEffect, now)
        && !MonsterElementalAilments.CannotInflict("shock", playerStats.GetValueOrDefault);

    internal static FlaskCurseAura[] FlaskCurseAuras(Player player, IReadOnlyDictionary<uint, int>? playerStats, double now)
    {
        if (!player.UtilityFlaskEffects.Any || playerStats is null || UtilityFlasksDisabled(player, playerStats)) return [];
        int despair = 0, vulnerability = 0;
        foreach (var effect in player.UtilityFlaskEffects.All())
        {
            if (effect.Ends <= now || effect.LocalStats is not { } local) continue;
            despair = Math.Max(despair, local.GetValueOrDefault(Stat.LocalUniqueFlaskNearbyEnemiesCursedWithLevelXDespairDuringFlaskEffect));
            vulnerability = Math.Max(vulnerability, local.GetValueOrDefault(Stat.LocalUniqueFlaskNearbyEnemiesCursedWithLevelXVulnerabilityDuringFlaskEffect));
        }
        if (despair <= 0 && vulnerability <= 0) return [];
        var skills = SkillsFor(player);
        long increased = (long)playerStats.GetValueOrDefault(Stat.SkillAreaOfEffectPlusPct)
            + playerStats.GetValueOrDefault(Stat.CurseAreaOfEffectPlusPct)
            + playerStats.GetValueOrDefault(Stat.CurseAuraSkillAreaOfEffectPlusPct);
        List<FlaskCurseAura> list = [];
        void Add(string effect, int level)
        {
            if (level <= 0) return;
            var curseStats = ItemCurseStats(skills, effect, level);
            if (curseStats.Count == 0) return;
            int baseRadius = 22 + curseStats.GetValueOrDefault(Stat.ActiveSkillBaseRadiusPlus);
            int radius = SkillArea.Radius(baseRadius, stat => stat switch
            {
                SkillArea.BaseIncreased => ActorScale.Saturate(increased),
                Stat.SkillAreaOfEffectPlusPctFinal
                    or Stat.MapPlayersSkillAreaOfEffectPlusPctFinal
                    or Stat.UltimatumSkillAreaOfEffectPlusPctFinal => playerStats.GetValueOrDefault(stat),
                _ => 0,
            }, spell: false);
            list.Add(new(effect, level, radius, curseStats));
        }
        Add("Despair", despair);
        Add("Vulnerability", vulnerability);
        return [.. list];
    }
}
