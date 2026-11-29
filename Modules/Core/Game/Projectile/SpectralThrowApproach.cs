using GameServer.Core;

public static partial class Game
{
    // ThrownWeaponProjectile on 3.29.3d: +0x168 -> +0x160 (0x141ab8a30) asks how far the weapon
    // travels before it stops, including its 2.76-cell launch offset. The action's MoveTo subtracts one.
    public static (int Range, int Precision)? SpectralThrowApproach(Player player, ushort skill, int effect, ushort sequence = 0)
    {
        if (!GatewayProjectileSkillProfiles.IsSelfThrownSpectralWeapon(SkillsFor(player).EffectId(effect))) return null;
        var row = ClientTables.TableOrNull("Projectiles")?.First("Id", "Metadata/Projectiles/ThrownWeapon");
        if (row is null) return null;

        var playerStats = CharacterPlayerStats(player);
        var own = SupportedSkill(player, skill).Stats;
        int PlayerStat(uint key) => playerStats.GetValueOrDefault(key);
        int Own(uint key) => own.GetValueOrDefault(key);
        int Get(uint key) => PlayerStat(key) + Own(key);
        int speedPct = SpectralThrowSpeedPercent(PlayerStat, Own);
        int variation = Get(Stat.ProjectileSpeedVariationPlusPctFinalWithMeleeWeaponAttacks);
        speedPct = SpectralThrowVariedSpeed(speedPct, variation, sequence, 0, player.Id, 0);
        float speed = row.Value.Int("ProjectileSpeed") * .092f * (1 + speedPct * .01f);
        float deceleration = SpectralThrowDeceleration(Get);
        // Preserve the native float operations at integer reach boundaries. A zero deceleration yields
        // no representable turnaround range and the Actor normalizes that range to its minimum of one.
        float reach = SelfThrownWeapon.DistanceAt(speed, deceleration, speed / deceleration) + 2.76f;
        int range = float.IsFinite(reach) ? (int)Math.Clamp((double)reach, 1, int.MaxValue) : 1;
        return (range, row.Value.Int("CollisionRadius") + 2);
    }

    // Common speed helper 0x141bb6080 seeds a fresh draw from this action's identity. The root uses
    // derived id zero; each detached projectile uses 2 + its index and the enclosing repeat count.
    static int SpectralThrowVariedSpeed(int speedPct, int variation, ushort sequence, uint derived, uint owner, uint repeats)
    {
        if (variation == 0) return speedPct;
        var random = new AnimationVariantSelector.NativeRandom([sequence, derived, owner, repeats, 0, 0, 0, 0]);
        float t = random.Uniform(2001) / 2000f;
        float factor = 1 + (-variation + (2f * variation) * t) / 100f;
        return (int)Math.Clamp((double)MathF.Floor((100f + speedPct) * factor + .5f) - 100, -99, int.MaxValue);
    }

    // Both the selected skill record and its approach read this integer. Include character equipment,
    // passives and the supported skill's raw inputs once. Native rounding is floor(value + 0.5).
    static int SpectralThrowSpeedPercent(Func<uint, int> player, Func<uint, int> own)
    {
        int Get(uint key) => player(key) + own(key);
        float factor = 100f + player(Stat.ProjectileSpeedPlusPct) + own(Stat.BaseProjectileSpeedPlusPct)
            + own(Stat.ProjectileSpeedPlusPct);
        factor *= Math.Max(0, 1 + Get(Stat.ActiveSkillProjectileSpeedPlusPctFinal) / 100f);
        factor *= Math.Max(0, 1 + Get(Stat.SupportSlowerProjectilesProjectileSpeedPlusPctFinal) / 100f);
        factor *= Math.Max(0, 1 + Get(Stat.UltimatumProjectileSpeedPlusPctFinal) / 100f);
        factor *= Math.Max(0, 1 + Get(Stat.PassiveMasteryMoreProjectileSpeedPlusPctFinal) / 100f);
        factor *= Math.Max(0, 1 + Get(Stat.PassiveMasteryLessProjectileSpeedPlusPctFinal) / 100f);
        return (int)Math.Clamp((double)MathF.Floor(factor + .5f) - 100, -99, int.MaxValue);
    }

    // Constructor 0x141ab79c0 gives an absolute override precedence over the percent modifier.
    static float SpectralThrowDeceleration(Func<uint, int> get) => get(Stat.SpectralThrowDecelerationOverride) is int forced and not 0
        ? forced : 100f * Math.Max(0, (100f + get(Stat.SpectralThrowProjectileDecelerationPlusPct)) / 100f);
}
