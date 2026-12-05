public static partial class Game
{
    static void KeepOnlyAdditionalTyrantAuraStats(Player player, List<AuraCatalog.Aura> auras)
    {
        Dictionary<uint, int>? own = null;
        for (int i = 0; i < auras.Count; i++)
        {
            var aura = auras[i];
            if (aura.EffectId != AuraCatalog.TyrantCrownAlly || aura.SkillStats is not { } received) continue;
            if (own is null)
            {
                if (ActiveUniqueHelmet(player) is not { } helmet) return;
                own = [];
                EmptySocketPools.ApplyItemSocketScaling([helmet], ItemsFor(player).Mods, own);
                if (own.Count == 0) return;
            }
            auras[i] = aura with
            {
                SkillStats = [.. received.Select(stat => (stat.Key,
                    Math.Max(0, stat.Value - own.GetValueOrDefault(stat.Key))))],
            };
        }
    }
}
