using GameServer.Core.Projectiles;

public static partial class Game
{
    static ProjectileEntity[] FrostboltsForNova(Player player, SupportedGem gem, (int X, int Y) aim, int? radius = null)
    {
        int count = gem.Stats.GetValueOrDefault(Stat.IceNovaNumberOfFrostBoltsToCastOn);
        if (count <= 0 || player.ProjectileRuntime is not { Active: true } session) return [];
        int reach = Math.Max(60, (radius ?? SkillRadius(player, gem.Stats, spell: true, gem.Effect)) + 30);
        return session.Runtime.Projectiles.Where(p => p.Use.Owner.Id == player.Id
                && p.Use.Payload is ProjectileOffense { FromTotem: false, FromTrapOrMine: false } shot
                && SkillsFor(player).EffectId(shot.Effect) is "FrostBolt" or "FrostBoltAltX" or "FrostBoltAltY" or "FrostBoltRoyale")
            .Where(p => Dist(aim, ((int)Math.Round(p.Position.X), (int)Math.Round(p.Position.Y))) <= reach)
            .OrderBy(p => Dist(aim, ((int)Math.Round(p.Position.X), (int)Math.Round(p.Position.Y))))
            .Take(count).ToArray();
    }

    // Native IceNova update 0x141c02c10: a Frostbolt ring finishes after 0.2 s, then pauses 0.3 s before expanding
    // again. These expansions keep their projectiles and critical roll; they are not new casts or repeat bonuses.
    static async Task FrostboltNovaEcho(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) from, (int X, int Y) aim, int repeats, SkillCriticalRoll? criticalRoll,
        ushort sequence, int? action, CooldownUseTicket? cooldownUse, double? swingAt,
        SacrificeUse sacrifice, double useMore)
    {
        int epoch = player.ProjectileEpoch;
        bool Alive() => !player.Closed && player.PlayerLife > 0 && player.ProjectileEpoch == epoch;
        bool Casting() => Alive() && (action is null || player.ActionCount == action) && (cooldownUse?.Current(player) ?? true)
            && SameTriggerSource(source, SupportedSkill(player, skillId));
        double cast = (CastMs(player, gem.Effect, skillId) ?? 700) / 1000d;
        double release = (swingAt ?? AreaTime(player)) + cast
            * Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject);
        await AreaDelay(player, Math.Max(.05, release - AreaTime(player)));
        await WhilePaused(player);
        if (!Casting()) return;
        ProjectileEntity[] bolts;
        ProjectileSession session;
        using (ProjectileMutation(player))
        {
            session = ProjectilesFor(player);
            bolts = FrostboltsForNova(player, source, aim);
            release = ProjectileWorldTime(player);
        }
        bool onBolts = bolts.Length > 0;
        // The explicit centers below already select the Frostbolts. The ordinary area resolver must not select
        // them a second time for each center or move an expired bolt's expansion back to the caster.
        var own = new Dictionary<uint, int>(source.Stats) { [Stat.IceNovaNumberOfFrostBoltsToCastOn] = 0 };
        var captured = source with { Stats = own };
        double boltMore = onBolts ? Math.Max(0, 1 + source.Stats.GetValueOrDefault(Stat.IceNovaDamageWhenCastOnFrostboltPlusPctFinal) / 100d) : 1;
        double interval = onBolts ? IceNovaRing.Seconds(SkillArtVariation(player, gem.Gem)) + .3 : cast;
        for (int index = 0; index <= repeats; index++)
        {
            if (index > 0 && !await WaitProjectileTime(player, release + interval * index, epoch)) return;
            if (!(onBolts ? Alive() && session.Active : Casting())) return;
            (int X, int Y)[] centers;
            using (ProjectileMutation(player))
                centers = onBolts ? session.Runtime.Projectiles.Where(p => bolts.Any(b => b.Id == p.Id))
                    .Select(p => ((int)Math.Round(p.Position.X), (int)Math.Round(p.Position.Y))).ToArray()
                    : [player.Walk.Position(ProjectileWorldTime(player))];
            await Task.WhenAll(centers.Select(center => AreaSkillHitForUse(null, player, skillId, gem,
                onBolts ? center : from, center, immediate: true, sequence: sequence,
                criticalRoll: criticalRoll, repeat: onBolts ? 0 : index, sacrifice: sacrifice,
                triggeredCurrent: () => onBolts ? Alive() && session.Active : Casting(),
                triggeredSpellSource: captured, hitAndAilmentMore: useMore * boltMore, releasedNova: true)));
        }
    }
}
