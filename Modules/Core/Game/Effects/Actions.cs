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
        for (int i = 0; i < count; i++)
        {
            var anchor = points[i % points.Length];
            var (x, y) = count > 1 ? ScatterDropPosition(player, anchor, rng) : anchor;
            var item = ItemCatalog.Create(baseType);
            if (stackSize > 1) item = item with { StackSize = (ushort)Math.Clamp(stackSize, 1, ushort.MaxValue) };
            var ground = new WorldItemObject(x, y, item);
            if (player.Instance is { } instance)
            {
                uint id = instance.Ground.Add(ground, player);
                ids.Add(id);
                player.Minions.OutputQueue.Add(new([], null, id, null, PlayerMinions.OutputKind.GroundItem, At: (x, y)));
            }
        }
        return ids;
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
                        if (DebuffsOf.TryGetValue(recipient, out var dset))
                        {
                            var curses = dset.Active.Where(d => d.Holder is null && IsPlayerCurseRow(d.Row)).ToArray();
                            if (curses.Length > 0)
                            {
                                foreach (var c in curses) { dset.Active.Remove(c); ClearPlayerDebuff(recipient, c); }
                                MarkPlayerStats(recipient, PlayerStatStep.Sources);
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
                        ClearMonsterChargesLocked(player.Area, enemy.Id, enemy.Monster);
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
                            break;
                        case "phasing":
                            recipient.PhasingUntil = 0;
                            break;
                        case "arcane_surge":
                            recipient.SupportGems.ClearArcaneSurge();
                            break;
                        case "fortify":
                            FortificationOf(recipient).Clear();
                            break;
                        default:
                            if (!string.IsNullOrEmpty(id)) RemoveTimedBuffLocked(recipient, id);
                            break;
                    }
                }
                break;
            }
            default:
                foreach (var recipient in ResolvePlayersLocked(player, to, radius, excludeSelf, now))
                    RemoveByRuleLocked(recipient, what, seconds, ReferenceEquals(recipient, player) ? now : AreaTime(recipient));
                break;
        }
    }
}
