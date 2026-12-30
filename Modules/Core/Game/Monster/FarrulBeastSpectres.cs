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

    static PlayerMinions.Aura[][] FarrulPresenceByMask = [];

    static void LoadFarrulPresenceAuras()
    {
        var templates = new Dictionary<string, (ushort Buff, int Radius)>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in ClientTables.TableOrEmpty("BuffTemplates"))
        {
            if (row.Text("Id") is not { } id) continue;
            if (id.Equals("farrulsfarricpresence", StringComparison.OrdinalIgnoreCase)
                || id.Equals("farrulsfertilepresence", StringComparison.OrdinalIgnoreCase)
                || id.Equals("farrulswildpresence", StringComparison.OrdinalIgnoreCase))
                templates[id] = (row.Int("BuffDefinitionsKey") is > 0 and var b ? checked((ushort)b) : (ushort)0,
                    row.Int("AuraRadius") is > 0 and var r ? r : 0);
        }

        PlayerMinions.Aura Build(string templateId, string modId, string family, ushort fallbackBuff, int fallbackRadius,
            (uint Key, int Value)[] fallbackStats)
        {
            ushort buff = fallbackBuff;
            int radius = fallbackRadius;
            if (templates.TryGetValue(templateId, out var t))
            {
                if (t.Buff > 0) buff = t.Buff;
                if (t.Radius > 0) radius = t.Radius;
            }
            var stats = fallbackStats;
            if (Items?.Mods.ById(modId) is { Stats.Count: > 0 } mod)
                stats = [.. mod.Stats.Select(s => (s.Id, s.Min))];
            return NativeMinionAura(family, buff, radius, stats);
        }

        var farric = Build("farrulsfarricpresence", "FarrulsFarricPresence", "FarrulsFarricPresence", 2661, 50,
        [
            (Stat.AccuracyRatingPlusPct, 80),
            (Stat.CriticalStrikeChancePlusPct, 120),
            (Stat.SelfTakeNoExtraDamageFromCriticalStrikes, 1),
        ]);
        var fertile = Build("farrulsfertilepresence", "FarrulsFertilePresence", "FarrulsFertilePresence", 2662, 50,
        [
            (Stat.DamagePlusPct, 100),
            (Stat.LifeRegenerationRatePerMinutePct, 180),
            (Stat.BaseCannotBeStunned, 1),
        ]);
        var wild = Build("farrulswildpresence", "FarrulsWildPresence", "FarrulsWildPresence", 2663, 50,
        [
            (Stat.AttackSpeedPlusPct, 20),
            (Stat.BaseCastSpeedPlusPct, 20),
            (Stat.BaseMovementVelocityPlusPct, 20),
            (Stat.ActionSpeedCannotBeReducedBelowBase, 1),
        ]);
        FarrulPresenceByMask = new PlayerMinions.Aura[8][];
        for (int mask = 0; mask < 8; mask++)
        {
            var list = new List<PlayerMinions.Aura>(3);
            if ((mask & 1) != 0) list.Add(farric);
            if ((mask & 2) != 0) list.Add(fertile);
            if ((mask & 4) != 0) list.Add(wild);
            FarrulPresenceByMask[mask] = list.Count == 0 ? [] : [.. list];
        }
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

    static PlayerMinions.Aura[] FarrulBeastSpectreAurasForMask(byte mask) =>
        FarrulPresenceByMask.Length == 8 ? FarrulPresenceByMask[mask & 7] : [];

    // MonsterVarieties species mods are all GenerationType 3 (innate/unique); rolled rare-pool affixes are Prefix/Suffix (1/2).
    // Splitting on GenerationType recovers species base mods and existing rolled affixes cleanly after a module hot reload.
    static (IReadOnlyList<ItemMod> BaseMods, IReadOnlyList<ItemMod> Affixes) SplitFarrulSpectreMods(IReadOnlyList<ItemMod> inherited)
    {
        if (inherited.Count == 0) return ([], []);
        List<ItemMod>? baseMods = null, affixes = null;
        for (int i = 0; i < inherited.Count; i++)
        {
            var mod = inherited[i];
            if (MonsterModRolls.Mods.ByHash(mod.Hash) is { GenerationType: MonsterModCatalog.Prefix or MonsterModCatalog.Suffix })
                (affixes ??= []).Add(mod);
            else
                (baseMods ??= []).Add(mod);
        }
        return (baseMods is null ? [] : baseMods, affixes is null ? [] : affixes);
    }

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
        else if (carryFrom is not null)
        {
            var (recoveredBase, recoveredAffixes) = SplitFarrulSpectreMods(baseMods);
            baseMods = recoveredBase;
            affixes = recoveredAffixes.Count == want
                ? recoveredAffixes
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
            return baseMods.Count == 0 ? baseInherited : MonsterModRolls.CreateWithHeld(baseMods, [],
                MonsterRarity.Normal, level);
        IReadOnlyList<ItemMod> combined = baseMods.Count == 0 ? affixes : [.. baseMods, .. affixes];
        return MonsterModRolls.CreateWithHeld(combined, [], MonsterRarity.Normal, level);
    }

    static bool ReconcileFarrulBeastSpectreModsLocked(Player player, GolemState.Golem fighter,
        IReadOnlyDictionary<uint, int> playerStats)
    {
        if (!IsBeastSpectre(fighter) || fighter.Monster.Variety is not { } variety) return false;
        int want = Math.Max(0, GolemStat(playerStats, Stat.RaisedBeastSpectresHaveXRandomModifiersPerArea));
        IReadOnlyList<ItemMod> baseMods;
        int current;
        if (FarrulSpectreMods.TryGetValue(fighter, out var state))
        {
            baseMods = state.BaseMods;
            current = state.RolledCount;
            if (want == current) return false;
        }
        else
        {
            var (recoveredBase, recoveredAffixes) = SplitFarrulSpectreMods(fighter.InheritedMods.Mods);
            baseMods = recoveredBase;
            current = recoveredAffixes.Count;
            if (want == current)
            {
                FarrulSpectreMods.AddOrUpdate(fighter, new FarrulSpectreModState
                {
                    RolledCount = current,
                    BaseMods = baseMods,
                    RolledAffixes = recoveredAffixes,
                });
                return false;
            }
        }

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
            : MonsterModRolls.CreateWithHeld(combined, [], MonsterRarity.Normal, fighter.Monster.Level);
        fighter.InputHash = 0;
        return true;
    }

    static void SyncFarrulSpectreOriginModsLocked(Player player, GolemState.Golem fighter)
    {
        if (!player.MinionOrigins.TryGetValue(fighter.Id, out var origin)) return;
        var m = fighter.Monster;
        player.MinionOrigins[fighter.Id] = origin with { Object = origin.Object with { Mods = m.Mods.Mods } };
        var magic = new BlobWriter();
        MagicProperties.Write(magic, (byte)m.Rarity, identified: true, m.Mods.Mods, m.Mods.NameWords, origin.Object.Name);
        magic.U8(0);
        player.Minions.OutputQueue.Add(new(InstanceEntities.ComponentUpdate(fighter.Id, 2, magic.ToArray()),
            $"Farrul spectre 0x{fighter.Id:x} mods", fighter.Id, m, WorldId: fighter.Id));
    }
}
