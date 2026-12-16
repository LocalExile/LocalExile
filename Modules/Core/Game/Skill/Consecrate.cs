public static partial class Game
{
    const string ConsecrateEffect = "TriggeredConsecrate";
    const string ConsecrateMod = "TriggeredConsecrateUnique__1";
    // GroundEffectTypes.Consecration uses 10 cells; the grant has no radius modifier of its own.
    const int ConsecrateRadius = 10;

    public static bool IsConsecrateGrant(WornGrantedSkills.Grant grant) =>
        grant.EffectId == ConsecrateEffect && grant.ModId == ConsecrateMod;

    static void TriggerConsecrateOnCriticalHitLocked(Player player, SpawnedMonster target)
    {
        if (target is not { Hostile: true, Invulnerable: false, EntranceGrace: false }
            || !CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0) return;

        var grants = AllWornGrantedSkillsOf(player);
        bool hasConsecrate = false;
        for (int i = 0; i < grants.Count; i++)
            if (IsConsecrateGrant(grants[i])) { hasConsecrate = true; break; }
        if (!hasConsecrate || InTown(player)) return;

        using var mutation = ProjectileMutation(player, advance: false);
        var at = player.Walk.Position(AreaTime(player));
        var session = ProjectilesFor(player);
        foreach (var source in PlayerSkillSourcesLocked(player))
        {
            if (!source.Active || source.WornGrant is not { } grant || !IsConsecrateGrant(grant)) continue;
            var gem = SupportedSkill(player, source.Id);
            if (!gem.RequirementsMet || gem.Stats.GetValueOrDefault(Stat.CastOnCritPct) <= 0
                || CaptureGemSourceLifetimeLocked(player, source.Id, source.Effect) is not { } lifetime) continue;
            if (TryReleaseStoredItemSpell(player, session, new(new(source.Id, gem), lifetime), at,
                "Consecrate", announce: true)) return;
        }
    }

    public static bool PlaceCompanionConsecrateLocked(Player player, SpawnedMonster companion,
        WornGrantedSkills.Grant grant, double now)
    {
        if (InTown(player) || player.Paused || player.PendingTransfer is not null) return false;
        var stats = SkillsFor(player).EffectStats(grant.Effect, grant.Level).ToDictionary(s => s.Item1, s => s.Item2);
        double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        System.Diagnostics.Debug.Assert(duration > 0 && stats.GetValueOrDefault(Stat.CastOnCritPct) == 100);
        if (duration <= 0) return false;

        using var mutation = ProjectileMutation(player, advance: false);
        var at = companion.Walk.Position(now);
        const FlaskGrounds.Kind kind = FlaskGrounds.Kind.ConsecratedGround;
        player.FlaskGrounds.Add(new(kind, at.X, at.Y, ConsecrateRadius, now + duration,
            QueueGroundArtLocked(player, kind, at, ConsecrateRadius))
        {
            LifeRegenerationPerMinutePct = stats.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct),
        });
        PresentNearby(player);
        ProjectilesFor(player).Enqueue(() => PublishFlaskChanges(player));
        return true;
    }

    static void ReleaseConsecrateLocked(Player player, ProjectileSession session, SupportedGem gem, (int X, int Y) at)
    {
        var caster = CharacterPlayerStats(player);
        var area = SkillAreaStats(player, gem.Stats, gem.Effect, caster);
        int radius = SkillArea.Radius(ConsecrateRadius, area.GetValueOrDefault, spell: true);
        double duration = SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            caster.GetValueOrDefault, gem.Stats.GetValueOrDefault, DurationKinds(player, gem.Effect));
        if (radius <= 0 || duration <= 0) return;

        var ground = CreateOwnConsecratedGroundLocked(player, at, radius, AreaTime(player) + duration, caster);
        if (ground.Kind == FlaskGrounds.Kind.ConsecratedGround)
            ground = ground with { LifeRegenerationPerMinutePct = gem.Stats.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct) };
        player.FlaskGrounds.Add(ground);
        PresentNearby(player);
        session.Enqueue(() => PublishFlaskChanges(player));
    }
}
