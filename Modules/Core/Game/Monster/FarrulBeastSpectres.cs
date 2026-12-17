using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed class FarrulSpectreModState
    {
        public int RolledCount;
        public IReadOnlyList<ItemMod> BaseMods = [];
        public IReadOnlyList<ItemMod> RolledAffixes = [];
    }

    static readonly RuleTable<GolemState.Golem, FarrulSpectreModState> FarrulSpectreMods = new();

    static (PlayerMinions.Aura Farric, PlayerMinions.Aura Fertile, PlayerMinions.Aura Wild) FarrulPresenceAuras;
    static PlayerMinions.Aura[] FarricPresenceOnly = [], FertilePresenceOnly = [], WildPresenceOnly = [];

    static void LoadFarrulPresenceAuras()
    {
        var templates = ClientTables.TableOrEmpty("BuffTemplates");
        var mods = ClientTables.TableOrEmpty("Mods");

        PlayerMinions.Aura Build(string templateId, string modId, string family, ushort fallbackBuff, int fallbackRadius,
            (uint Key, int Value)[] fallbackStats)
        {
            ushort buff = fallbackBuff;
            int radius = fallbackRadius;
            foreach (var row in templates)
            {
                if (!string.Equals(row.Text("Id"), templateId, StringComparison.OrdinalIgnoreCase)) continue;
                if (row.Int("BuffDefinitionsKey") is > 0 and var b) buff = checked((ushort)b);
                if (row.Int("AuraRadius") is > 0 and var r) radius = r;
                break;
            }
            var stats = fallbackStats;
            foreach (var row in mods)
            {
                if (!string.Equals(row.Text("Id"), modId, StringComparison.Ordinal)) continue;
                var loaded = new List<(uint Key, int Value)>(4);
                for (int i = 1; i <= 4; i++)
                {
                    if (row.IntOrNull($"StatsKey{i}") is not { } statRow || statRow < 0) continue;
                    loaded.Add(((uint)statRow + 1, row.Int($"Stat{i}Min")));
                }
                if (loaded.Count > 0) stats = [.. loaded];
                break;
            }
            return NativeMinionAura(family, buff, radius, stats);
        }

        FarrulPresenceAuras = (
            Build("farrulsfarricpresence", "FarrulsFarricPresence", "FarrulsFarricPresence", 2661, 50,
            [
                (Stat.AccuracyRatingPlusPct, 80),
                (Stat.CriticalStrikeChancePlusPct, 120),
                (Stat.SelfTakeNoExtraDamageFromCriticalStrikes, 1),
            ]),
            Build("farrulsfertilepresence", "FarrulsFertilePresence", "FarrulsFertilePresence", 2662, 50,
            [
                (Stat.DamagePlusPct, 100),
                (Stat.LifeRegenerationRatePerMinutePct, 180),
                (Stat.BaseCannotBeStunned, 1),
            ]),
            Build("farrulswildpresence", "FarrulsWildPresence", "FarrulsWildPresence", 2663, 50,
            [
                (Stat.AttackSpeedPlusPct, 20),
                (Stat.BaseCastSpeedPlusPct, 20),
                (Stat.BaseMovementVelocityPlusPct, 20),
                (Stat.ActionSpeedCannotBeReducedBelowBase, 1),
            ]));
        FarricPresenceOnly = [FarrulPresenceAuras.Farric];
        FertilePresenceOnly = [FarrulPresenceAuras.Fertile];
        WildPresenceOnly = [FarrulPresenceAuras.Wild];
    }

    static bool IsBeastVariety(MonsterCatalog.Variety variety) =>
        MonsterModRolls.HasVarietyTag(variety.Row, "beast");

    static bool IsBeastSpectre(GolemState.Golem fighter) =>
        fighter.Definition.Kind == "Spectre" && fighter.Monster is { Variety: { } variety, SummonerId: null }
        && IsBeastVariety(variety);

    static byte FarrulBeastSpectreMask(Player player, GolemState.Golem source)
    {
        if (!IsBeastSpectre(source)) return 0;
        var stats = CharacterPlayerStats(player);
        byte mask = 0;
        if (GolemStat(stats, Stat.RaisedBeastSpectresHaveFarrulsFarricPresence) != 0) mask |= 1;
        if (GolemStat(stats, Stat.RaisedBeastSpectresHaveFarrulsFertilePresence) != 0) mask |= 2;
        if (GolemStat(stats, Stat.RaisedBeastSpectresHaveFarrulsWildPresence) != 0) mask |= 4;
        return mask;
    }

    static PlayerMinions.Aura[] FarrulBeastSpectreAurasForMask(byte mask) => mask switch
    {
        0 => [],
        1 => FarricPresenceOnly,
        2 => FertilePresenceOnly,
        4 => WildPresenceOnly,
        _ => [
            .. ((mask & 1) != 0 ? FarricPresenceOnly : []),
            .. ((mask & 2) != 0 ? FertilePresenceOnly : []),
            .. ((mask & 4) != 0 ? WildPresenceOnly : []),
        ],
    };

    static MonsterModSet? ApplyFarrulBeastSpectreMods(Player player, MonsterCatalog.Variety variety, byte level,
        IReadOnlyDictionary<uint, int> playerStats, MonsterModSet? baseInherited, GolemState.Golem? carryFrom,
        out FarrulSpectreModState? state)
    {
        state = null;
        if (!IsBeastVariety(variety)) return baseInherited;
        int want = Math.Max(0, GolemStat(playerStats, Stat.RaisedBeastSpectresHaveXRandomModifiersPerArea));
        IReadOnlyList<ItemMod> baseMods = baseInherited?.Mods ?? [];
        IReadOnlyList<ItemMod> affixes;
        if (carryFrom is not null && FarrulSpectreMods.TryGetValue(carryFrom, out var prior))
        {
            baseMods = prior.BaseMods;
            affixes = prior.RolledCount == want
                ? prior.RolledAffixes
                : want > 0 ? MonsterModRolls.RollAffixes(variety, level, want, AreaRng(player)) : [];
        }
        else
        {
            affixes = want > 0 ? MonsterModRolls.RollAffixes(variety, level, want, AreaRng(player)) : [];
        }
        state = new FarrulSpectreModState
        {
            RolledCount = want,
            BaseMods = baseMods,
            RolledAffixes = affixes,
        };
        if (affixes.Count == 0)
            return baseMods.Count == 0 ? baseInherited : MonsterModRolls.Create(baseMods, [], MonsterRarity.Normal, level);
        IReadOnlyList<ItemMod> combined = baseMods.Count == 0 ? affixes : [.. baseMods, .. affixes];
        return MonsterModRolls.Create(combined, [], MonsterRarity.Normal, level);
    }

    static void ReconcileFarrulBeastSpectreModsLocked(Player player, GolemState.Golem fighter,
        IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        if (!IsBeastSpectre(fighter) || fighter.Monster.Variety is not { } variety) return;
        int want = Math.Max(0, GolemStat(playerStats, Stat.RaisedBeastSpectresHaveXRandomModifiersPerArea));
        FarrulSpectreMods.TryGetValue(fighter, out var state);
        int current = state?.RolledCount ?? 0;
        if (want == current) return;

        IReadOnlyList<ItemMod> baseMods = state?.BaseMods ?? fighter.InheritedMods.Mods;
        IReadOnlyList<ItemMod> affixes = want > 0
            ? MonsterModRolls.RollAffixes(variety, fighter.Monster.Level, want, AreaRng(player))
            : [];
        FarrulSpectreMods.AddOrUpdate(fighter, new FarrulSpectreModState
        {
            RolledCount = want,
            BaseMods = baseMods,
            RolledAffixes = affixes,
        });
        IReadOnlyList<ItemMod> combined = baseMods.Count == 0 ? affixes
            : affixes.Count == 0 ? baseMods
            : [.. baseMods, .. affixes];
        fighter.InheritedMods = combined.Count == 0
            ? MonsterModSet.None
            : MonsterModRolls.Create(combined, [], MonsterRarity.Normal, fighter.Monster.Level);
        fighter.InputHash = 0;
    }
}
