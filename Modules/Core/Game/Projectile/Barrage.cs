using GameServer.Core.Projectiles;

public static partial class Game
{
    static bool IsBarrageGem(string? effect) => effect is "Barrage" or "BarrageAltX";

    static void ScheduleBarrage(Player player, ProjectileSession session, ushort skill, int effect,
        double startedAt, double attackSeconds, ushort sequence, Func<bool> valid, Func<double, ProjectileUse> capture, Action? completed = null)
    {
        if (ResolveProjectileDefinition(effect) is not { } definition) return;
        var stats = MergeSkillStats(CharacterPlayerStats(player), SupportedSkill(player, skill).Stats);
        int Get(uint key) => stats.GetValueOrDefault(key);
        int count = (int)Math.Clamp((long)definition.Parameters.Resolve(Get, 1, ArrowsFor(player, effect)).Count
            + Get(Stat.BarrageNumOfAdditionalProjectiles), 1, 256);
        int extra = Math.Clamp(Get(Stat.BarrageFinalVolleyFiresXAdditionalProjectilesSimultaneously), 0, 255);
        bool spread = Get(Stat.NoBarrageProjectileSpread) == 0;
        bool returnAtEdges = Get(Stat.FirstAndFinalBarrageProjectilesReturn) != 0;
        var (first, interval) = BarrageReleaseTiming(player, attackSeconds, count);
        int total = count;
        session.Schedule(ProjectileRuntime.Time(startedAt + first), valid, () =>
        {
            var use = capture(first);
            int sacrificedArrows = (use.Payload as ProjectileOffense)?.SacrificedMinionArrows ?? 0;
            total = (int)Math.Min(256L, (long)count + sacrificedArrows);
            double gap = total == count ? interval
                : interval * Math.Max(1, count - 1) / Math.Max(1, total - 1);
            for (int i = 1; i < total; i++)
            {
                int ordinal = i;
                session.Schedule(ProjectileRuntime.Time(startedAt + first + i * gap), valid,
                    () => Group(use, ordinal, total), ordinal == total - 1 ? completed : null);
            }
            return Group(use, 0, total);
        }, () => { if (total == 1) completed?.Invoke(); });

        ProjectileUse Group(ProjectileUse use, int ordinal, int groupTotal)
        {
            bool edge = ordinal == 0 || ordinal == groupTotal - 1;
            int groupCount = edge ? 1 + extra : 1;
            var profile = use.Profile with { Count = groupCount, Returns = use.Profile.Returns || returnAtEdges && edge };
            if (profile.NativeVolley is { Angles: not null })
                profile = profile with { NativeVolley = profile.NativeVolley with
                {
                    Angles = RandomVolleyAngles(sequence, groupCount, use.Emitter.Id, use.Aim - use.Origin, (uint)ordinal),
                } };
            if (profile.ReturnRolls is not null)
                profile = profile with { ReturnRolls = ReturnRolls(sequence, groupCount, use.Emitter.Id, (uint)ordinal) };
            // A group shares its contact history. Later launches are independent and may hit that target again.
            if (!spread) return use with { Profile = profile };
            var rng = new AnimationVariantSelector.NativeRandom([sequence, use.Emitter.Id, (uint)ordinal]);
            float offset = rng.Range(-MathF.PI / 72, MathF.PI / 72);
            return use with { Profile = profile, Aim = use.Origin + (use.Aim - use.Origin).Rotate(offset) };
        }
    }

    static (double First, double Interval) BarrageReleaseTiming(Player player, double attackSeconds, int projectiles)
    {
        string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO")
            ?? SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject;
        var weapon = AnimationWeaponProfileFor(player);
        string stance = weapon.Bow ? "bow" : weapon.Shield ? "wand_shield" : weapon.DualWield ? "wand_wand" : "wand";
        string loop = $"barrage_{stance}";
        int windup = Animations.ClipLengthMs(ao, loop + "_start")
            ?? Animations.ClipLengthMs(ao, $"barrage_start_{stance}") ?? (weapon.Bow ? 800 : 633);
        int repeat = Animations.ClipLengthMs(ao, loop) ?? 200;
        double contact = Animations.SkillAttackContact(ao, weapon, loop)?.Contact ?? .33;
        // Each rig has a separate windup and loop. Scale their combined timeline to the paid attack duration.
        double scale = attackSeconds / Math.Max(1, windup + repeat * projectiles);
        return ((windup + repeat * contact) * scale, repeat * scale);
    }
}
