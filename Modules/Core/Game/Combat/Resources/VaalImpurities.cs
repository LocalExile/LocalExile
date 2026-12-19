using GameServer.Core.World;

public static partial class Game
{
    const ushort ImpurityFireEnemyRow = 1124, ImpurityIceEnemyRow = 1125, ImpurityLightningEnemyRow = 1126;

    static ushort ImpurityEnemyRow(string effect) => effect switch
    {
        "VaalImpurityOfFire" => ImpurityFireEnemyRow,
        "VaalImpurityOfIce" => ImpurityIceEnemyRow,
        "VaalImpurityOfLightning" => ImpurityLightningEnemyRow,
        _ => 0,
    };

    static string? ImpurityMark(ushort row) => row switch
    {
        ImpurityFireEnemyRow => "VaalImpurityOfFire",
        ImpurityIceEnemyRow => "VaalImpurityOfIce",
        ImpurityLightningEnemyRow => "VaalImpurityOfLightning",
        _ => null,
    };

    static Dictionary<ushort, double>? AddImpurityEnemyAuras(Player player, double now, List<PassiveBuffAuras.Aura> auras)
    {
        if (player.PlayerLife == 0 || InTown(player) || !TemporaryAuraStates.TryGetValue(player, out var state)) return null;
        Dictionary<ushort, double>? deadlines = null;
        foreach (var (skill, active) in state.Active)
        {
            ushort row = ImpurityEnemyRow(active.Aura.EffectId);
            if (row == 0 || active.Until <= now || !player.Auras.TryGetValue(skill, out var aura) || aura.Buff != active.Aura.Buff)
                continue;
            int radius = AuraRadius.Of(aura, player.Pools.AuraAreaPct, SkillsFor(player), Stats);
            auras.Add(new(0, aura.EffectId, row, radius, [3], []));
            (deadlines ??= [])[row] = active.Until;
        }
        return deadlines;
    }

    // Only hits consult the enemy aura. Its per-caster mark also ends at the deadline even before the next presentation.
    static HitResistances.Mods ImpurityHitMods(SpawnedMonster monster, double now, HitResistances.Mods mods)
    {
        foreach (var ((source, row), _) in monster.PlayerAuras)
        {
            if (ImpurityMark(row) is not { } mark || !monster.SourceMarked(source, mark, now)) continue;
            mods = row switch
            {
                ImpurityFireEnemyRow => mods with { IgnoreFire = true },
                ImpurityIceEnemyRow => mods with { IgnoreCold = true },
                ImpurityLightningEnemyRow => mods with { IgnoreLightning = true },
                _ => mods,
            };
        }
        return mods;
    }

    static DamagePacket MitigateMonsterHit(SpawnedMonster target, DamagePacket packet, double now,
        Penetration.PerType penetration = default, int cannotPenetrateOrIgnore = 0, bool elementalUsesLowestResistance = false,
        Random? random = null, bool invertElemental = false)
    {
        var mods = ImpurityHitMods(target, now, new(0, 0, 0, cannotPenetrateOrIgnore)
            { ElementalUsesLowestResistance = elementalUsesLowestResistance });
        bool hasElemental = !packet[DamageType.Fire].IsZero || !packet[DamageType.Cold].IsZero || !packet[DamageType.Lightning].IsZero;
        var elemental = hasElemental ? ReadElementalHitResistances(target, packet, now, penetration, default, mods) : default;
        var mitigatedRanges = new DamageRange[5];
        bool allUnchanged = true;
        DamageRange? scaledPendingChaos = null;
        for (int ti = 0; ti < 5; ti++)
        {
            var type = (DamageType)ti;
            var range = packet[type];
            if (range.IsZero) continue;
            if (target.Effects.IsImmuneTo(type) || AvoidsMonsterDamageType(target, random))
            {
                allUnchanged = false;
                continue;
            }
            var (resistanceType, value) = ElementalHitResistance(target, type, penetration, now, default, mods, elemental);
            double factor = Math.Max(0, 1 - HitResistances.FinalValue(resistanceType, value, default, mods, invertElemental) / 100);
            mitigatedRanges[ti] = factor == 1 ? range : range.Scale(factor).Normalized.NonNegative;
            if (factor != 1) allUnchanged = false;
        }
        var pendingChaos = packet.PendingChaosGain;
        if (!pendingChaos.IsZero)
        {
            if (target.Effects.IsImmuneTo(DamageType.Chaos) || AvoidsMonsterDamageType(target, random))
            {
                scaledPendingChaos = default;
                allUnchanged = false;
            }
            else
            {
                var (resistanceType, value) = ElementalHitResistance(target, DamageType.Chaos, penetration, now, default, mods, elemental);
                double factor = Math.Max(0, 1 - HitResistances.FinalValue(resistanceType, value, default, mods, invertElemental) / 100);
                scaledPendingChaos = factor == 1 ? pendingChaos : pendingChaos.Scale(factor).Normalized.NonNegative;
                if (factor != 1) allUnchanged = false;
            }
        }
        return allUnchanged ? packet : packet.WithSelectedRanges(mitigatedRanges, scaledPendingChaos);
    }
}
