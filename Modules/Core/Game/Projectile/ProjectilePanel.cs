using GameServer.Core.Projectiles;

public static partial class Game
{
    // These are native description inputs, projected only onto the outgoing skill record.
    // Never put final counts back into supported/raw stats and resolve quantity modifiers twice.
    public static void ApplyProjectilePanelStats(int effect, Dictionary<uint, int> stats) =>
        ApplyProjectilePanelStats(effect, stats, stats.TryGetValue(Stat.MainHandWeaponType, out int hand)
            ? hand : ArrowsForSkill(effect) ? WeaponTypeStats.Bow : WeaponTypeStats.EmptyHand);

    public static void ApplyProjectilePanelStats(int effect, Dictionary<uint, int> stats, int mainHandType) =>
        ApplyProjectilePanelStats(effect, stats, mainHandType,
            (name, value) => { if (name is var key) stats[key] = value; },
            name => { if (name is var key) stats.Remove(key); },
            (profile, parameters) => parameters.PanelStats?.Invoke(profile, stats));

    internal static void ApplyProjectilePanelStats(int effect, SkillStatMap stats, int mainHandType)
    {
        ApplyProjectilePanelStats(effect, stats, mainHandType,
            stats.Set,
            name => stats.Remove(name),
            (profile, parameters) =>
            {
                if (parameters.PanelStatsWrites is { } writes)
                {
                    writes(profile, stats.Set);
                    return;
                }
                if (parameters.PanelStats is not { } panel) return;
                // External callbacks use the public Dictionary API, which cannot report a write equal to the value
                // already present; the built-in parameters above use PanelStatsWrites so every write is kept.
                var pairs = stats.PairsUntracked();
                var before = new Dictionary<uint, int>(pairs.Length);
                foreach (var (key, value) in pairs) before[key] = value;
                var after = new Dictionary<uint, int>(before);
                panel(profile, after);
                foreach (var (key, value) in after)
                    if (!before.TryGetValue(key, out int old) || old != value) stats.Set(key, value);
                foreach (uint key in before.Keys)
                    if (!after.ContainsKey(key)) stats.Remove(key);
            });
    }

    static void ApplyProjectilePanelStats(int effect, IReadOnlyDictionary<uint, int>? stats, int mainHandType,
        Action<uint, int> put, Action<uint> remove, Action<ProjectileProfile, ProjectileSkillParameters> panel)
    {
        if (ResolveProjectilePanelParameters(effect) is not { } parameters) return;
        int Get(uint key) => key == Stat.MainHandWeaponType ? mainHandType
            : stats is not null && stats.TryGetValue(key, out int value) ? value : 0;
        ProjectileProfile profile;
        bool arrows = FiresArrows(effect, mainHandType, Get(Stat.SkillCanFireArrows));
        try { profile = parameters.Resolve(Get, 1, arrows); }
        catch (InvalidOperationException ex)
        {
            // An unavailable recipe must not prevent the rest of the skill list from reaching the client.
            Console.WriteLine($"[gateway] {Skills.EffectId(effect)} projectile panel unavailable: {ex.Message}");
            return;
        }
        // Arrow Nova's record describes the volley that leaves the landing cell, not its single payload arrow: the
        // client builds that volley from total_number_of_projectiles_to_fire, and 1 left it with one arrow
        // (live 2026-11-04: one SplitArrowDefault child instead of the nine the stats resolve to).
        var volley = Get(Stat.ProjectilesRain) != 0 && profile.EndEmission is { } rain ? rain.Child : profile;
        var effectId = Skills.EffectId(effect);
        int total = IsBarrageGem(effectId) ? BarrageProjectileCount(volley.Count, Get) : volley.Count;
        // The client draws Vaal Fireball's spiral itself and runs no calculator on the record: its final count includes
        // base_number_of_projectiles_in_spiral_nova - 1. The split conversion's profile already carries that.
        if (effectId == "VaalFireball" && Get(Stat.ModifiersToNumberOfProjectilesInsteadApplyToSplitting) == 0)
            total = (int)Math.Min(256, total + Math.Max(0L, Get(Stat.BaseNumberOfProjectilesInSpiralNova) - 1L));
        switch (effectId)
        {
            case GhostCannonsEffect:
                int basis = Get(Stat.TriggeredGhostCannonsBaseNumberOfCannonsToFire);
                Put(Stat.TriggeredGhostCannonsNumberOfCannonsToFire, GhostCannonCount(basis, total));
                total = 1;
                break;
            case BoneNovaEffect or IcicleBurstEffect:
                total = Math.Min(ItemNovaRayLimit, total);
                break;
        }
        Put(Stat.TotalNumberOfProjectilesToFire, total);
        Put(Stat.VirtualTotalNumberOfProjectiles, total);
        if (arrows)
        {
            Put(Stat.TotalNumberOfArrowsToFire, total);
            Put(Stat.VirtualTotalNumberOfArrows, total);
        }
        else
        {
            Remove(Stat.TotalNumberOfArrowsToFire);
            Remove(Stat.VirtualTotalNumberOfArrows);
            Remove(Stat.VirtualArrowNumberToSplit);
        }
        Put(Stat.ProjectileNumberOfTargetsToPierce, profile.CannotPierce || profile.Pierce < 0 ? 0 : profile.Pierce);
        Put(Stat.VirtualAlwaysPierce, !profile.CannotPierce && profile.Pierce < 0 ? 1 : 0);
        Put(Stat.VirtualProjectilesCannotPierce, profile.CannotPierce ? 1 : 0);
        // The native generic pierce rows require both competing arrow aliases to be zero.
        // Their applicable contributions are already included in the profile's combined budget.
        Put(Stat.ArrowNumberOfTargetsToPierce, 0);
        Put(Stat.ArrowsAlwaysPierce, 0);
        // Ground bounces are the skill's chains too (Rolling Magma's display_projectiles_chain_when_impacting_ground): the
        // client draws its own orb's bounces from this count, and with 0 it stopped at the first landing (live 2026-11-01).
        Put(Stat.VirtualNumberOfChainsForProjectiles, profile.CannotChain ? 0 : profile.Chain + profile.GroundChains);
        Put(Stat.VirtualNumberOfForksForProjectilesFinal, profile.CannotFork ? 0 : profile.Fork);
        Put(Stat.VirtualProjectilesCannotChain, profile.CannotChain ? 1 : 0);
        Put(Stat.VirtualProjectilesCannotFork, profile.CannotFork ? 1 : 0);
        if (effectId != VaalLightningArrowEffect
            && (Get(Stat.KineticBoltForksApplyToZigZags) != 0 || profile.ZigZags > 0))
        {
            Put(Stat.KineticBoltNumberOfZigZags, profile.ZigZags);
            if (Get(Stat.KineticBoltForksApplyToZigZags) != 0)
                Put(Stat.TheoreticalNumberOfForks, Math.Max(Get(Stat.TheoreticalNumberOfForks), profile.Fork));
        }
        int split = effectId switch
        {
            BoneNovaEffect or IcicleBurstEffect => ItemNovaSplitCount(volley),
            GhostCannonsEffect => GhostCannonSplitCount(volley),
            _ => volley.CannotSplit ? 0 : volley.Split,
        };
        Put(Stat.VirtualProjectileNumberToSplit, split);
        if (arrows) Put(Stat.VirtualArrowNumberToSplit, split);
        Put(Stat.ProjectilesCannotSplit, volley.CannotSplit ? 1 : 0);
        Put(Stat.ProjectilesReturn, !profile.CannotReturn && profile.Returns ? 1 : 0);
        Put(Stat.ProjectileReturnPctChance, profile.CannotReturn ? 0 : profile.ReturnChancePercent);
        Put(Stat.SkillProjectilesCannotReturn, profile.CannotReturn ? 1 : 0);
        Put(Stat.ReturningProjectilesAlwaysPierce, !profile.CannotReturn && !profile.CannotPierce
            && (profile.Returns || profile.ReturnChancePercent > 0) && profile.PierceAllOnReturn ? 1 : 0);
        if (profile.NativeVolley?.Nova == true) Put(Stat.ProjectilesNova, 1);
        panel(profile, parameters);

        void Put(uint name, int value) { if (name is var key) put(key, value); }
        void Remove(uint name) { if (name is var key) remove(key); }
    }
}
