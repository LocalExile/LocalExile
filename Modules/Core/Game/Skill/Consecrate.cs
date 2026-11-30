public static partial class Game
{
    const string ConsecrateEffect = "TriggeredConsecrate";
    const string ConsecrateMod = "TriggeredConsecrateUnique__1";
    // GroundEffectTypes.Consecration uses 10 cells; the grant has no radius modifier of its own.
    const int ConsecrateRadius = 10;

    static bool IsConsecrateGrant(WornGrantedSkills.Grant grant) =>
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
