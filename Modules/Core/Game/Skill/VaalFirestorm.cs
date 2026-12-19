using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const string VaalFirestormEffect = "VaalFirestorm";
    const int VaalFirestormSpread = 25;

    // Shared Vaal Firestorm release for direct, totem and placed proxies: the meteor ring sprays from the caster's
    // origin direction toward the aim, with a burning ground under every impact.
    static void ReleaseVaalFirestorm(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) from, (int X, int Y) aim, Func<bool> current,
        IReadOnlyDictionary<uint, int> caster, double damageMore,
        Action<(int X, int Y), int, double> hit, bool proxy, TotemState.Totem? totem = null,
        bool mine = false, bool trap = false, int? artVariation = null)
    {
        if (!session.Active || !current()) return;
        var area = player.Area;
        int Own(uint key) => source.Stats.GetValueOrDefault(key);
        int Caster(uint key) => caster.GetValueOrDefault(key);
        int count = Own(Stat.VaalFirestormNumberOfMeteors);
        double interval = Own(Stat.FireStormFireballDelayMs) / 1000d * Math.Max(.01,
            1 + (Own(Stat.FireStormFireballDelayPlusPct) + Caster(Stat.FireStormFireballDelayPlusPct)) / 100d);
        if (count <= 0 || interval <= 0) return;
        var areaStats = SkillAreaStats(player, source.Stats, gem.Effect, caster);
        int Area(uint key) => areaStats.GetValueOrDefault(key);
        int radius = SkillArea.Radius(SkillArea.BaseRadius(VaalFirestormEffect, Area), Area, spell: true,
            Math.Max(0, 1 + Own(Stat.VaalFirestormGemExplosionAreaOfEffectPlusPctFinal) / 100d));
        int spread = SkillRadius(player, VaalFirestormSpread, source.Stats, spell: true, gem.Effect, caster);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.FirestormDropBurningGroundDurationMs),
            Caster, Own, SkillDurationModifiers.Kinds.Vaal);
        double dps = FireSpellGroundDps(player, source.Stats, caster, areaStats, duration,
            Own(Stat.BaseFireDamageToDealPerMinute), mine: mine, trap: trap, totem: totem is not null) * damageMore;
        var loot = KillLootSupport.Read(source.Stats);
        int variation = artVariation ?? SentSkillStat(player, gem.Id, Stat.SkillArtVariation, gem.Effect)
            ?? SkillArtBase.Variation(SkillsFor(player), gem.Effect, WornSkillArt(player, gem.Gem),
                Own(Stat.SkillArtVariation));
        var art = ProjectileSession.FirestormArt(variation);
        long spacing = Math.Max(1, ProjectileRuntime.Time(interval));
        long start = session.Runtime.Now;
        double direction = Math.Atan2((double)aim.Y - from.Y, (double)aim.X - from.X);
        for (int i = 0; i < count; i++)
        {
            bool last = i == count - 1;
            double progress = last ? 1 : i / (double)(count - 1);
            double angle = direction + 2 * Math.Tau * progress;
            double distance = spread * (1 - progress);
            var point = (X: aim.X + (int)Math.Round(distance * Math.Cos(angle)),
                Y: aim.Y + (int)Math.Round(distance * Math.Sin(angle)));
            session.ScheduleContact(start + spacing * (i + 1), () => current() && ReferenceEquals(player.Area, area), () =>
            {
                session.Effect(point.X, point.Y, last ? art.Large : art.Small,
                    ProjectileRuntime.Time(.4), radius);
                session.PlaceDamageGround(ProjectileSession.Vector(point), radius, duration, DamageType.Fire, dps,
                    session.Runtime.Now, loot: loot, proxy: proxy, totem: totem);
                hit(point, radius, damageMore);
            });
        }
    }

    public sealed partial class ProjectileSession
    {
        internal bool ScheduleVaalFirestorm((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) from, (int X, int Y) aim, ushort sequence, double releaseAt, Func<bool> current,
            VaalUseReservation paid)
        {
            using var mutation = ProjectileMutation(Player, advance: false);
            if (!Active || !current() || !paid.Executed) return false;
            var area = Player.Area;
            var source = SupportedSkill(Player, gem.Id);
            var sacrifice = new SacrificeUse(Player, gem.Id, gem.Effect, gem.Gem);
            var critical = paid.CriticalRoll ?? CaptureSkillCriticalRoll(Player, gem.Id);
            int variation = SentSkillStat(Player, gem.Id, Stat.SkillArtVariation, gem.Effect)
                ?? SuspendedSpellArt(gem.Effect, source, WornSkillArt(Player, gem.Gem));
            bool CurrentStorm() => Active && Player.PlayerLife > 0 && ReferenceEquals(Player.Area, area)
                && RetainedVaalPaymentCurrent(Player, paid, gem.Id, gem.Effect) && sacrifice.Current
                && SameTriggerSource(source, SupportedSkill(Player, gem.Id));
            ScheduleContact(ProjectileRuntime.Time(releaseAt), () => current() && CurrentStorm(), () =>
                ReleaseVaalFirestorm(Player, this, gem, source, from, aim, CurrentStorm,
                    CharacterPlayerStats(Player), paid.PactDamageMore, (point, radius, more) =>
                    {
                        Enqueue(() => AreaSkillHitForUse(null, Player, gem.Id, gem, point, point, immediate: true,
                            sequence: sequence, hitAndAilmentMore: more, radiusOverride: radius,
                            criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: CurrentStorm,
                            triggeredSpellSource: source, savedVaalPayment: paid));
                    }, proxy: false, artVariation: variation));
            return true;
        }
    }
}
