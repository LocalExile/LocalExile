using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const string KaruiFireArrow = "Metadata/Projectiles/LegionKaruiFireArrow";

    // The five arrows leave at different contacts, then all surviving arrows accelerate
    // at the same second_form cue. Keep the direction of each contact on the original facing.
    static bool LaunchFireSpray(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo arrow, int action, (int X, int Y) from, (int X, int Y) aim,
        ushort sequence, double startedAt, double seconds)
    {
        var catalog = SkillsFor(player);
        if (attack.Effect is not int effect || monster.Variety is not { } variety || arrow.AnimationKey is not { } animation
            || catalog.MonsterContact(variety.Id, animation, sequence) is not { LengthMs: > 0, Contacts: { Count: > 0 } contacts } clip
            || clip.FirstEvent("second_form") is not { } change || contacts.Any(c => c.Point is null || c.Ms >= change.Ms))
            return false;

        var stats = NativeMonsterSkillStats(catalog, effect, monster.Level);
        double speedFactor = 1 + NativeMonsterStat(stats, Stat.IceSpearSecondFormProjectileSpeedPlusPctFinal) / 100d;
        double scale = NativeMonsterStat(stats, Stat.UseScaledContactOffset) != 0 ? variety.ModelScale : 1;
        double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        long At(int ms)
        {
            double delay = seconds * ms / clip.LengthMs;
            return ProjectileRuntime.Time(player.Connection.LockstepClient ? LockstepShotAt(startedAt, delay) : startedAt + delay);
        }

        var session = ProjectilesFor(player);
        session.Advance();
        long changeAt = At(change.Ms);
        foreach (var (ms, contact) in contacts)
        {
            var point = contact!.Value.Scaled(scale);
            var origin = MonsterCombos.ComputeEventOrigin(from, point, facing);
            var target = (origin.X + (origin.X - from.X), origin.Y + (origin.Y - from.Y));
            var launch = attack with { Release = new(clip.Animation, (double)ms / clip.LengthMs, point, false) };
            session.Schedule(At(ms), () => MonsterActionCurrent(player, id, monster, action) && !InGracePeriod(player), () =>
            {
                var use = MonsterProjectileUse(session, id, monster, launch, arrow, action,
                    orderedAim: target, sequence: sequence, releasedFrom: origin);
                double distance = Math.Max(0, changeAt - session.Runtime.Now) * use.Profile.Speed / ProjectileRuntime.QuantaPerSecond;
                var shot = (HostileProjectileOffense)use.Payload!;
                // fire_projectile/rig.amd has end, proj_complete, proj_create and transition.
                return use with
                {
                    Profile = use.Profile with { FormChange = new(distance, speedFactor, use.Profile.Pierce) },
                    Payload = shot with { Presentation = (shot.Presentation ?? new()) with { SecondFormClip = 1 } },
                };
            });
        }
        return true;
    }
}
