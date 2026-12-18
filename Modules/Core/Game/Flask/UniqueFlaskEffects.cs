using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int FlaskNearbyRadius = 30;
    const uint FlaskShockHolder = 0x4653_484B; // 'FSHK'
    const uint FlaskPetrifyHolder = 0x4650_4554; // 'FPET'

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
        public readonly List<(double Through, double Until, double RatePerSecond)> ZerphiInstances = [];
        public readonly List<(double Through, double Until, double RatePerSecond)> CoruscatingInstances = [];
        public double VaalSoulCarry;
        public double VaalSoulThrough = double.NegativeInfinity;
        public int DegradingSpeed = -1;
        public bool PendingVaalSoulsPublish;

        public void Reset(GameArea? area)
        {
            Area = area;
            ZerphiInstances.Clear();
            CoruscatingInstances.Clear();
            VaalSoulCarry = 0;
            VaalSoulThrough = double.NegativeInfinity;
            DegradingSpeed = -1;
            PendingVaalSoulsPublish = false;
        }
    }

    static readonly RuleTable<Player, DivinationBuffState> DivinationBuffStates = new();
    static readonly RuleTable<Player, FlaskUniqueResourceState> FlaskUniqueResources = new();

    internal static void ForgetUniqueFlaskEffects(Player player)
    {
        DivinationBuffStates.Remove(player);
        FlaskUniqueResources.Remove(player);
        RecoveryUniqueBuffs.Remove(player);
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
            res.CoruscatingInstances.Add((now, now + duration, removed / duration));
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
                player.AuraStatsDirty = true;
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

    internal static void SyncFlaskSelfShockLocked(Player player, double now, Func<uint, int> get)
    {
        // Each Vessel of Vinktar use rolls once. An avoided use cannot cancel another flask's Shock.
        double until = now;
        foreach (var effect in player.UtilityFlaskEffects.All())
        {
            if (effect.Started > now || effect.Ends <= now || effect.LocalStats?.GetValueOrDefault(Stat.LocalUniqueFlaskShockedDuringFlaskEffect) is not > 0)
                continue;
            // The panel already includes base Shock avoidance and avoidance of all elemental ailments.
            effect.SelfShockAvoided ??= RandomRolls.Chance(get(Stat.AvoidShockPct), 100, AreaRng(player));
            if (!effect.SelfShockAvoided.Value)
                until = Math.Max(until, effect.Ends);
        }
        player.ElementalAilments.HoldShock(FlaskShockHolder, until > now ? 50 : 0, until, now, get);
    }

    // A unique flask's own buffs: BuffDefinitions rows named after the flask (unique_flask_rumis_concoction "Rumi's
    // Concoction", flask_petrification "Replica Rumi's Concoction"). No client table links a flask or its mods to them,
    // so the unique's name (its Words HASH32 on the item) picks the one visible row of that Name. Flasks with a row per
    // rolled mod (Vessel of Vinktar), a renamed row (Lavianga's Cup) or a keystone row (Zealot's Oath, Eldritch Battery)
    // go by their local stat instead. Rows are looked up by Id at data load, never by row number.
    static readonly (uint Stat, string BuffId)[] UniqueFlaskStatBuffIds =
    [
        (Stat.LocalUniqueFlaskLeechLightningDamagePctAsLifeDuringFlaskEffect, "lightning_flask"),
        (Stat.LocalUniqueFlaskLeechLightningDamagePctAsManaDuringFlaskEffect, "lightning_flask"),
        (Stat.LocalUniqueFlaskMinimumAddedLightningDamageToAttacksDuringFlaskEffect, "lightning_flask_attack_damage"),
        (Stat.LocalUniqueFlaskMinimumAddedLightningDamageToSpellsDuringFlaskEffect, "lightning_flask_spell_damage"),
        (Stat.LocalUniqueFlaskPhysicalDamagePctConvertedToLightningDuringFlaskEffect, "lightning_flask_physical_to_lightning"),
        (Stat.LocalUniqueFlaskLightningResistancePenetrationPctDuringFlaskEffect, "lightning_flask_lightning_penetration"),
        (Stat.LocalUniqueVinktarsFlaskShockProliferationRadiusDuringFlaskEffect, "lightning_flask_shock_proliferation"),
        // Replica Rumi's Concoction keeps Rumi's Concoction's block mods and shows its icon too (poewiki).
        (Stat.LocalUniqueFlaskBlockPctWhileHealing, "unique_flask_rumis_concoction"),
        (Stat.LocalUniqueFlaskSpellBlockPctWhileHealing, "unique_flask_rumis_concoction"),
        (Stat.LocalUniqueFlaskNoManaCostWhileHealing, "unique_flask_laviangas_cup"),
        (Stat.LocalFlaskZealotsOath, "unique_flask_zealots_oath"),
        (Stat.LocalGrantEldritchBatteryDuringFlaskEffect, "unique_flask_eldritch_battery"),
    ];
    const int UniqueItemWordlist = 6;

    static Dictionary<uint, ushort> UniqueFlaskNameBuffRows = [];
    static (uint Stat, ushort Row)[] UniqueFlaskStatBuffRows = [];

    /// <summary>Fills the unique flask buff rows at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadUniqueFlaskBuffData()
    {
        UniqueFlaskNameBuffRows = [];
        UniqueFlaskStatBuffRows = [];
        if (!ClientTables.Has("BuffDefinitions") || !ClientTables.Has("Words")) return;
        var byId = new Dictionary<string, ushort>(StringComparer.Ordinal);
        var byName = new Dictionary<string, ushort?>(StringComparer.Ordinal); // null: several visible rows share it
        foreach (var row in ClientTables.Table("BuffDefinitions"))
        {
            if (row.Text("Id") is { Length: > 0 } id) byId.TryAdd(id, (ushort)row.Index);
            if (row.Bool("Invisible") || row.Text("Name") is not { Length: > 0 } name) continue;
            byName[name] = byName.ContainsKey(name) ? null : (ushort)row.Index;
        }
        var names = new Dictionary<uint, ushort>();
        foreach (var word in ClientTables.Table("Words"))
            if (word.IntOrNull("Wordlist") == UniqueItemWordlist && word.Text("Text") is { Length: > 0 } text
                // "The Overflowing Chalice" has the buff row "Overflowing Chalice".
                && (byName.GetValueOrDefault(text) ?? (text.StartsWith("The ", StringComparison.Ordinal)
                    ? byName.GetValueOrDefault(text[4..]) : null)) is ushort row)
                names.TryAdd(word.UInt("HASH32"), row);
        UniqueFlaskNameBuffRows = names;
        UniqueFlaskStatBuffRows = [.. UniqueFlaskStatBuffIds.Where(e => byId.ContainsKey(e.BuffId)).Select(e => (e.Stat, byId[e.BuffId]))];
    }

    /// <summary>The unique flask's own buff rows (see <see cref="UniqueFlaskStatBuffIds"/>), shown beside the base
    /// flask's buff for the same time: Replica Rumi's Concoction shows Granite Flask, Rumi's Concoction and Replica
    /// Rumi's Concoction (poewiki).</summary>
    internal static IReadOnlyList<ushort> UniqueFlaskBuffRows(Item item, IReadOnlyDictionary<uint, int> local)
    {
        if (item.Rarity != ItemRarity.Unique) return [];
        var rows = new List<ushort>();
        foreach (uint word in item.NameWords)
            if (UniqueFlaskNameBuffRows.TryGetValue(word, out ushort row) && !rows.Contains(row)) rows.Add(row);
        foreach (var (stat, row) in UniqueFlaskStatBuffRows)
            if (local.GetValueOrDefault(stat) != 0 && !rows.Contains(row)) rows.Add(row);
        return rows;
    }

    sealed record RecoveryUniqueBuff(GameArea Area, ushort Tag, ushort Row, Flasks.Effect[] Effects);
    static readonly RuleTable<Player, List<RecoveryUniqueBuff>> RecoveryUniqueBuffs = new();

    /// <summary>A life, mana or hybrid unique flask's own buffs (Blood of the Karui, Divination Distillate): on the
    /// flask's cell for its longest recovery, until all of that use's recovery effects end
    /// (<see cref="EndRecoveryUniqueFlaskBuffs"/>).</summary>
    internal static void ShowRecoveryUniqueFlaskBuffs(Player player, Item flask, IReadOnlyDictionary<uint, int> local,
        IReadOnlyList<Flasks.Effect> effects, byte slot, bool withDuration)
    {
        if (effects.Count == 0 || UniqueFlaskBuffRows(flask, local) is not { Count: > 0 } rows) return;
        double now = effects.Min(e => e.Started);
        var list = RecoveryUniqueBuffs.GetOrCreateValue(player);
        list.RemoveAll(b => !ReferenceEquals(b.Area, player.Area));
        foreach (ushort row in rows)
        {
            // One icon per row: another use while an earlier one still recovers or waits extends that icon.
            int shown = list.FindIndex(b => b.Row == row);
            IEnumerable<Flasks.Effect> held = shown >= 0 ? list[shown].Effects.Where(e => player.FlaskEffects.Remaining(e) > 0) : [];
            Flasks.Effect[] all = [.. held, .. effects];
            ushort tag = shown >= 0 ? list[shown].Tag : player.NextBuff++;
            // A queued use recovers later: the icon runs until the projected end of the last recovery it covers.
            double seconds = all.Max(e => player.FlaskEffects.ExpectedEnd(e, double.PositiveInfinity) ?? e.Ends) - now;
            RecoveryUniqueBuff entry = new(player.Area, tag, row, all);
            if (shown >= 0) list[shown] = entry; else list.Add(entry);
            player.Area.Buffs.Set(player.Id, Flasks.Buff(player.Id, tag, row, slot, withDuration ? seconds : null));
        }
    }

    /// <summary>Takes off the recovery unique flask buffs whose use has no recovery effect left running.</summary>
    internal static void EndRecoveryUniqueFlaskBuffs(Player player)
    {
        if (!RecoveryUniqueBuffs.TryGetValue(player, out var list)) return;
        list.RemoveAll(b =>
        {
            if (!ReferenceEquals(b.Area, player.Area)) return true;
            if (b.Effects.Any(e => player.FlaskEffects.Remaining(e) > 0)) return false;
            player.Area.Buffs.Clear(player.Id, b.Row, player.Id, tag: b.Tag);
            return true;
        });
    }

    /// <summary>Replica Rumi's Concoction, "Petrified during Effect": action speed reduced by 100% as a freeze does (it is
    /// not one: freeze immunity does not stop it), so the player cannot move or use skills until the effect ends; an
    /// action-speed floor (Kaom's Roots, Unstoppable, One Step Ahead) lifts it (poewiki, Replica Rumi's Concoction).</summary>
    internal static void SyncFlaskPetrificationLocked(Player player, double now)
    {
        double until = now;
        foreach (var effect in player.UtilityFlaskEffects.All())
            if (effect.Started <= now && effect.Ends > now
                && effect.LocalStats?.GetValueOrDefault(Stat.LocalFlaskIsPetrified) > 0)
                until = Math.Max(until, effect.Ends);
        double previousAction = player.ElementalAilments.ActionFactor(now);
        player.ElementalAilments.HoldActionStop(FlaskPetrifyHolder, until, now);
        PlayerAilmentsChangedLocked(player, previousAction, now);
    }

    // Two copies can tick on different second boundaries. Rebuild on changes to the winning value.
    static int DegradingFlaskSpeed(Player player, double now)
    {
        int best = -1;
        foreach (var effect in player.UtilityFlaskEffects.All())
        {
            if (effect.Started > now || effect.Ends <= now || effect.LocalStats is not { } local) continue;
            int baseSpeed = local.GetValueOrDefault(Stat.LocalAttackCastMovementSpeedPlusPctDuringFlaskEffect);
            int perSec = local.GetValueOrDefault(Stat.LocalAttackCastMovementSpeedPlusPctPerSecondDuringFlaskEffect);
            if (baseSpeed == 0 && perSec == 0) continue;
            int elapsed = (int)Math.Min(int.MaxValue, Math.Floor(now - effect.Started));
            int raw = ActorScale.Saturate(Math.Max(0L, baseSpeed + (long)elapsed * perSec));
            best = Math.Max(best, UtilityFlasks.Scale(raw, effect.EffectPower));
        }
        return best;
    }

    internal static IEnumerable<UtilityFlasks.Source> DynamicUniqueFlaskSources(Player player, double now)
    {
        int speed = DegradingFlaskSpeed(player, now);
        if (speed <= 0) yield break;
        const string group = "mod degrading_speed";
        yield return new(group, Stat.AttackSpeedPlusPct, speed);
        yield return new(group, Stat.BaseCastSpeedPlusPct, speed);
        yield return new(group, Stat.BaseMovementVelocityPlusPct, speed);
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
            res.VaalSoulCarry += VaalSoulsPerSecond(perMin, LeagueFor(player)) * (through - from);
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
            if (existingRes.DegradingSpeed >= 0) recompute = true;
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
        // Settle before EndDue removes expired uses. The strongest rate can change at each start and end.
        List<(double Start, double End, int Rate)>? intervals = null;
        bool running = false;
        double first = now;
        foreach (var effect in player.UtilityFlaskEffects.All())
        {
            if (effect.Started > now || gone(effect) || effect.LocalStats is not { } local) continue;
            int perMin = local.GetValueOrDefault(Stat.LocalFlaskVaalSoulsGainedPerMinuteDuringEffect);
            if (perMin <= 0 || effect.Ends <= effect.Started) continue;
            first = Math.Min(first, effect.Started);
            running |= effect.Ends > now;
            (intervals ??= []).Add((effect.Started, effect.Ends, perMin));
        }
        if (intervals is not null)
        {
            var res = UniqueFlaskResourcesFor(player);
            double from = Math.Max(first, res.VaalSoulThrough);
            while (from < now)
            {
                double next = now;
                int rate = 0;
                foreach (var use in intervals)
                {
                    if (use.End <= from) continue;
                    if (use.Start > from) next = Math.Min(next, use.Start);
                    else
                    {
                        rate = Math.Max(rate, use.Rate);
                        next = Math.Min(next, use.End);
                    }
                }
                if (rate > 0) AccrueVaalSoulIntervalLocked(player, res, now, rate, from, next);
                else
                {
                    res.VaalSoulCarry = 0;
                    if (next > res.VaalSoulThrough) res.VaalSoulThrough = next;
                }
                from = next;
            }
        }
        if (!running && FlaskUniqueResources.TryGetValue(player, out var doneRes))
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
            player.AuraStatsDirty = true;
            MarkPlayerStats(player, PlayerStatStep.Sources);
            recompute = true;
        }

        if (FlaskUniqueResources.TryGetValue(player, out var existingRes)
            && (staleArea || !ReferenceEquals(existingRes.Area, player.Area)))
        {
            if (existingRes.DegradingSpeed >= 0) recompute = true;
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
                res.DegradingSpeed = -1;
            }
            return;
        }

        int speed = player.UtilityFlaskEffects.Any ? DegradingFlaskSpeed(player, now) : -1;
        if (speed >= 0 || FlaskUniqueResources.TryGetValue(player, out _))
        {
            var res = UniqueFlaskResourcesFor(player);
            if (res.DegradingSpeed != speed)
            {
                res.DegradingSpeed = speed;
                recompute = true;
            }
        }
    }

    internal static bool HasPendingUniqueFlaskEffects(Player player) =>
        !InTown(player) && DivinationBuffStates.TryGetValue(player, out var div)
        && div.Active is not null && ReferenceEquals(div.Area, player.Area);

    internal static uint ActiveDivinationBuffKey(Player player) =>
        !InTown(player) && DivinationBuffStates.TryGetValue(player, out var div)
        && div.Active is { } active && ReferenceEquals(div.Area, player.Area) && AreaTime(player) < div.Until
            ? ((uint)active.BuffRow << 16) | div.Tag : 0u;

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

    internal static int DivinationBuffStatValue(Player player, uint stat, double now)
    {
        if (InTown(player) || !DivinationBuffStates.TryGetValue(player, out var div)
            || div.Active is not { } active || !ReferenceEquals(div.Area, player.Area) || now >= div.Until)
            return 0;
        return active.Stats.GetValueOrDefault(stat);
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
                if (effect.Started > now || effect.Ends <= now || effect.LocalStats is not { } local) continue;
                int raw = local.GetValueOrDefault(Stat.LocalFlaskLifeGainOnSkillUsePctManaCost);
                if (raw > 0) bestPct = Math.Max(bestPct, UtilityFlasks.Scale(raw, effect.EffectPower));
            }
        }
        if (bestPct <= 0) return;
        var res = UniqueFlaskResourcesFor(player);
        res.ZerphiInstances.Add((now, now + 4.0, manaSpent * (double)bestPct / 100.0 / 4.0));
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
                double dt = Math.Min(to, inst.Until) - Math.Max(from, inst.Through);
                if (dt > 0 && mult > 0) life += inst.RatePerSecond * dt * mult;
                if (inst.Until <= to) res.ZerphiInstances.RemoveAt(i);
                else if (to > inst.Through) res.ZerphiInstances[i] = (to, inst.Until, inst.RatePerSecond);
            }
        }
        if (res.CoruscatingInstances.Count > 0)
        {
            double mult = EnergyShield.RegenerationMultiplier(get);
            for (int i = res.CoruscatingInstances.Count - 1; i >= 0; i--)
            {
                var inst = res.CoruscatingInstances[i];
                double dt = Math.Min(to, inst.Until) - Math.Max(from, inst.Through);
                if (dt > 0 && mult > 0) es += inst.RatePerSecond * dt * mult;
                if (inst.Until <= to) res.CoruscatingInstances.RemoveAt(i);
                else if (to > inst.Through) res.CoruscatingInstances[i] = (to, inst.Until, inst.RatePerSecond);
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
            if (effect.Started > now || effect.Ends <= now || effect.LocalStats is not { } local) continue;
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
