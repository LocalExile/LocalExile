using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // Implementations for expanded effect actions:
    //   count, drop, and expanded remove (buffs, charges, curses, ailments).

    // ---- 1. Stored actor counters (action: count) --------------------------------------------------------------------

    sealed class RuleCounterStore
    {
        public readonly Dictionary<string, (double Value, double Until)> Values = new(StringComparer.OrdinalIgnoreCase);
    }

    static readonly RuleTable<Player, RuleCounterStore> PlayerRuleCounters = new();
    static readonly RuleTable<SpawnedMonster, RuleCounterStore> MonsterRuleCounters = new();

    static double ReadCounter(RuleCounterStore store, string name, double now)
    {
        lock (store)
        {
            if (!store.Values.TryGetValue(name, out var entry)) return 0;
            if (now > 0 && now >= entry.Until) { store.Values.Remove(name); return 0; }
            return entry.Value;
        }
    }

    static double MutateCounter(RuleCounterStore store, string name, string change, double amount, double max, double seconds, double now)
    {
        lock (store)
        {
            double current = 0;
            if (store.Values.TryGetValue(name, out var existing) && !(now > 0 && now >= existing.Until))
                current = existing.Value;
            double next = change switch
            {
                "set" => amount,
                "reset" => 0,
                _ => current + amount,
            };
            if (max > 0) next = Math.Min(max, next);
            if (next < 0) next = 0;
            if (change == "reset" || next == 0)
            {
                store.Values.Remove(name);
                return 0;
            }
            double until = seconds > 0 ? now + seconds : double.PositiveInfinity;
            store.Values[name] = (next, until);
            return next;
        }
    }

    public static double RuleCounterValue(Player player, string name, double now = 0) =>
        PlayerRuleCounters.TryGetValue(player, out var store) ? ReadCounter(store, name, now) : 0;

    public static double RuleCounterValue(SpawnedMonster monster, string name, double now = 0) =>
        MonsterRuleCounters.TryGetValue(monster, out var store) ? ReadCounter(store, name, now) : 0;

    public static double ChangeRuleCounterLocked(Player player, string name, string change, double amount,
        double max = 0, double seconds = 0, double now = 0) =>
        MutateCounter(PlayerRuleCounters.GetOrCreateValue(player), name, change, amount, max, seconds, now > 0 ? now : ProjectileWorldTime(player));

    public static double ChangeRuleCounterLocked(SpawnedMonster monster, string name, string change, double amount,
        double max = 0, double seconds = 0, double now = 0) =>
        MutateCounter(MonsterRuleCounters.GetOrCreateValue(monster), name, change, amount, max, seconds, now);

    // ---- 2. Drop items on the ground (action: drop) ------------------------------------------------------------------

    /// <summary>Creates and drops <paramref name="count"/> item(s) of base type <paramref name="what"/> on walkable
    /// ground at <paramref name="points"/>.</summary>
    public static List<uint> DropByRuleLocked(Player player, string what, (int X, int Y)[] points,
        int count, int stackSize, double now)
    {
        var ids = new List<uint>();
        if (string.IsNullOrWhiteSpace(what) || count <= 0 || points.Length == 0) return ids;
        var catalog = ItemsFor(player);
        var baseType = catalog.Find(what) ?? catalog.ById(what);
        if (baseType is null) return ids;
        var rng = AreaRng(player);
        byte itemLevel = baseType.MaxStack > 1 ? (byte)0 : (byte)Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        ushort stack = (ushort)Math.Clamp(stackSize, 1, Math.Max(1, (int)baseType.MaxStack));
        for (int i = 0; i < count; i++)
        {
            var anchor = points[i % points.Length];
            var (x, y) = count > 1 ? ScatterDropPosition(player, anchor, rng) : anchor;
            if (!WalkableCell(player, x, y)) (x, y) = NearestWalkableDrop(player, x, y);
            var item = ItemCatalog.Create(baseType) with { StackSize = stack, ItemLevel = itemLevel };
            var ground = new WorldItemObject(x, y, item);
            if (player.Instance is { } instance)
            {
                uint id = instance.Ground.Add(ground, player);
                if (id == 0) continue;
                ids.Add(id);
                player.Minions.OutputQueue.Add(new([], null, id, null, PlayerMinions.OutputKind.GroundItem, At: (x, y)));
            }
        }
        return ids;

        static bool WalkableCell(Player p, int x, int y) =>
            (p.Layout.Walkable is not { } floor || floor(x, y)) && !p.Barrier.Contains((x, y));

        static (int X, int Y) NearestWalkableDrop(Player p, int x, int y)
        {
            for (int r = 1; r <= 6; r++)
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == r && WalkableCell(p, x + dx, y + dy))
                            return (x + dx, y + dy);
            return (x, y);
        }
    }

    // ---- 3. Expanded remove (ailments, curses, charges, buffs) -------------------------------------------------------

    public static void RemoveExtendedByRuleLocked(Player player, CombatEvent e, string what, string buffName,
        string to, string of, double seconds, double radius, double count, string? flags, string? kinds, double now)
    {
        bool excludeSelf = TargetFlag(flags, "exclude_self");
        bool playersOnly = TargetFlag(flags, "players_only");

        switch (what)
        {
            case "curses" or "hexes":
                if (to is "enemy" or "enemies_near" or "enemies_area")
                {
                    foreach (var enemy in ResolveEnemiesLocked(player, e, to, of, radius, count, now))
                        ClearMonsterCursesLocked(player, enemy.Monster, includeMarks: what == "curses");
                }
                else
                {
                    foreach (var recipient in ResolvePlayersLocked(player, to, radius, excludeSelf, now))
                    {
                        if (what == "curses")
                        {
                            RemovePlayerCurses(recipient);
                            Automation(recipient).StatRevision++;
                        }
                        else if (DebuffsOf.TryGetValue(recipient, out var dset))
                        {
                            var hexes = dset.Active.Where(d => d.Holder is null && IsPlayerCurseRow(d.Row)).ToArray();
                            if (hexes.Length > 0)
                            {
                                foreach (var c in hexes)
                                {
                                    dset.Active.Remove(c);
                                    dset.ActiveCurses.Remove(c.Row);
                                    if (c.Row != 0) recipient.Area.Buffs.Clear(recipient.Id, c.Row, c.Caster);
                                }
                                MarkPlayerStats(recipient, PlayerStatStep.Sources);
                                Automation(recipient).StatRevision++;
                            }
                        }
                    }
                }
                break;
            case "charges" or "endurance_charges" or "frenzy_charges" or "power_charges":
                ChargeType[] types = what switch
                {
                    "endurance_charges" => [ChargeType.Endurance],
                    "frenzy_charges" => [ChargeType.Frenzy],
                    "power_charges" => [ChargeType.Power],
                    _ => Charges.Types,
                };
                if (to is "enemy" or "enemies_near" or "enemies_area")
                {
                    foreach (var enemy in ResolveEnemiesLocked(player, e, to, of, radius, count, now))
                        foreach (var type in types)
                            LoseMonsterChargeLocked(player.Area, enemy.Id, enemy.Monster, type, now, count: 0);
                }
                else
                {
                    foreach (var recipient in ResolvePlayersLocked(player, to, radius, excludeSelf, now))
                        foreach (var type in types)
                            ChargesOf(recipient).Enqueue(new ChargeEvent.RuleGain(new(type, ChargeGains.Gain.All, "remove rule")));
                    if (to == "minions" || (to == "allies_near" && !playersOnly))
                        foreach (var (owner, minion) in ResolveMinionsLocked(player, to, ParseTargetKinds(kinds), radius, playersOnly, now))
                            foreach (var type in types)
                                GrantMinionChargeByRuleLocked(owner, minion, type, "lose_all", 0, now);
                }
                break;
            case "buff" or "onslaught" or "phasing" or "arcane_surge" or "fortify":
            {
                string id = what == "buff" ? buffName : what;
                foreach (var recipient in ResolvePlayersLocked(player, to, radius, excludeSelf, now))
                {
                    double rNow = AreaTime(recipient);
                    switch (id.ToLowerInvariant())
                    {
                        case "onslaught":
                            KillOnslaughtOf(recipient).Until = rNow - 1;
                            MarkPlayerStats(recipient, PlayerStatStep.Onslaught);
                            if (ItemsFor(recipient).Onslaught is { } onslaught && !recipient.UtilityFlaskEffects.ShowsOnslaught
                                && !recipient.MagebloodBuffs.Values.Any(b => b.Extra is not null))
                                recipient.Area.Buffs.Clear(recipient.Id, onslaught.BuffRow, recipient.Id);
                            PresentStats(recipient);
                            break;
                        case "phasing":
                            recipient.PhasingUntil = 0;
                            if (!recipient.IsPhasing) recipient.Area.Buffs.Clear(recipient.Id, PhasingBuffRow, recipient.Id);
                            MarkPlayerStats(recipient, PlayerStatStep.Sources);
                            PresentStats(recipient);
                            break;
                        case "arcane_surge":
                            recipient.SupportGems.ClearArcaneSurge();
                            if (recipient.SupportGems.PresentedArcaneSurge != 0 && !ManaFlaskArcaneSurge(recipient))
                            {
                                recipient.Area.Buffs.Clear(recipient.Id, ArcaneSurgeBuffRow, recipient.Id);
                                recipient.SupportGems.PresentedArcaneSurge = 0;
                            }
                            MarkPlayerStats(recipient, PlayerStatStep.Sources);
                            PresentStats(recipient);
                            break;
                        case "fortify":
                            FortificationOf(recipient).Clear();
                            recipient.Area.Buffs.Clear(recipient.Id, FortificationBuffRow, recipient.Id);
                            MarkPlayerStats(recipient, PlayerStatStep.Sources);
                            PresentStats(recipient);
                            break;
                        default:
                            if (!string.IsNullOrEmpty(id)) RemoveTimedBuffLocked(recipient, id);
                            break;
                    }
                }
                break;
            }
            default:
                if (to is "enemy" or "enemies_near" or "enemies_area")
                {
                    bool all = what == "ailments", elemental = all || what == "elemental";
                    foreach (var enemy in ResolveEnemiesLocked(player, e, to, of, radius, count, now))
                    {
                        var m = enemy.Monster;
                        bool changed = false;
                        if (all || what == "bleeding") { m.Bleeds.Clear(); changed = true; }
                        if (all || what == "poison") { m.Poisons.Clear(); changed = true; }
                        if (elemental || what == "ignite") { m.Ignites.Clear(); changed = true; }
                        if (elemental || what == "chill_freeze")
                        {
                            changed |= m.Ailments.RemoveActive(MonsterElementalAilments.Kind.Chill, now);
                            changed |= m.Ailments.RemoveActive(MonsterElementalAilments.Kind.Freeze, now);
                        }
                        if (elemental || what == "shock")
                            changed |= m.Ailments.RemoveActive(MonsterElementalAilments.Kind.Shock, now);
                        if (changed) m.PresentationChanged?.Invoke();
                    }
                }
                else
                {
                    foreach (var recipient in ResolvePlayersLocked(player, to, radius, excludeSelf, now))
                        RemoveByRuleLocked(recipient, what, seconds, ReferenceEquals(recipient, player) ? now : AreaTime(recipient));
                }
                break;
        }
    }
}
