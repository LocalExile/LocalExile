using GameServer.Core.Projectiles;

public static partial class Game
{
    const string VaalRainOfArrowsEffect = "VaalRainOfArrows";

    public sealed partial class ProjectileSession
    {
        // Use the common rain's fall time and start each new sequence after a half-second.
        const double VaalRainOfArrowsArrowSpacing = .04;
        const double VaalRainOfArrowsFall = .218;
        const double VaalRainOfArrowsFirstImpact = .35;

        // Shared Vaal Rain of Arrows release for direct, totem and trap/mine deliveries.
        internal void ReleaseVaalRainOfArrows((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, ushort sequence, Func<bool> current, SupportedGem source,
            IReadOnlyDictionary<uint, int> caster, SkillCriticalRoll? critical, double damageMore, SacrificeUse? sacrifice,
            TotemState.Totem? totem = null, bool? placedMine = null, (int X, int Y)? placedFrom = null,
            int? artVariation = null)
        {
            if (!Active || !current()) return;
            var area = Player.Area;
            bool ActiveInArea() => Active && Player.PlayerLife > 0 && ReferenceEquals(Player.Area, area) && current();
            var roll = critical ?? CaptureSkillCriticalRoll(Player, gem.Id);
            var use = CaptureGemProjectile(Player, this, gem.Id, gem, aim, roll, weaponHand: null, sequence: sequence,
                sacrifice: sacrifice, capturedSkill: source, hitAndAilmentMore: damageMore, from: placedFrom,
                totem: totem, placedMine: placedMine,
                additionalArrows: totem is null && placedMine is null && placedFrom is null ? TakeBowArrows(Player, gem.Effect) : 0,
                capturedArtVariation: artVariation);
            var shot = (ProjectileOffense)use.Payload!;
            int ownMaim = source.Stats.GetValueOrDefault(Stat.MaimEffectPlusPct);
            int casterMaim = caster.GetValueOrDefault(Stat.MaimEffectPlusPct);
            int increase = ActorScale.Saturate((long)ownMaim + casterMaim);
            int slow = ActorScale.Saturate(Math.Max(0, 30L * (100L + increase) / 100L));
            use = use with
            {
                Payload = shot with
                {
                    AreaVisual = null, Presentation = new(), ClientPredicted = true, ProjectileAttack = true,
                    MaimChance = source.Stats.GetValueOrDefault(Stat.GlobalMaimOnHit) > 0 ? 100 : shot.MaimChance,
                    MaimMovementSlowPct = slow,
                },
            };
            int count = Math.Clamp(use.Profile.Count, 1, 256);
            int waves = 1 + Math.Clamp(source.Stats.GetValueOrDefault(Stat.RainOfArrowsAdditionalSequences), 0, 4);
            string? down = Art.Animated("expanding_rain_of_arrows_arrow", shot.ArtVariation)
                ?? Art.Animated("expanding_rain_of_arrows_arrow", 0);
            string? impact = Art.Animated("expanding_rain_of_arrows_explosion", shot.ArtVariation)
                ?? Art.Animated("expanding_rain_of_arrows_explosion", 0);
            var (radius, spread) = RainArea(Player, VaalRainOfArrowsEffect, gem.Effect, source.Stats, caster);
            var target = Vector(aim);
            if (ExtraRainOfArrowsWave(Player, source.Stats)) waves++;
            long waveSpacing = ProjectileRuntime.Time(RainOfArrowsWaveSpacing);
            long started = Runtime.Now;
            for (int wave = 0; wave < waves; wave++)
            {
                var waveRoll = wave == 0 ? roll : roll.Independent();
                ScheduleContact(started + wave * waveSpacing, ActiveInArea, () => StartWave(waveRoll));
            }

            void StartWave(SkillCriticalRoll waveRoll)
            {
                var waveUse = use with { Payload = ((ProjectileOffense)use.Payload!) with { CriticalRoll = waveRoll } };
                long now = Runtime.Now;
                double time = ProjectileWorldTime(Player);
                var enemies = area.MonstersNear(aim, spread)
                    .Where(e => e.Value is { Hostile: true, Dead: false, Life: > 0, WorldHidden: false, OwnerId: null })
                    .Select(e => Vector(e.Value.Walk.Position(time))).ToArray();
                var landings = RainLandings(VaalRainOfArrowsEffect, target, count, spread, enemies, AreaRng(Player));
                for (int step = 0; step < landings.Count; step++)
                {
                    var at = landings[step];
                    long lands = now + ProjectileRuntime.Time(VaalRainOfArrowsFirstImpact + step * VaalRainOfArrowsArrowSpacing);
                    var direction = at - use.Origin;
                    float facing = direction.Length < .001 ? 0 : (float)Math.Atan2(direction.X, -direction.Y);
                    ScheduleContact(lands - ProjectileRuntime.Time(VaalRainOfArrowsFall), ActiveInArea,
                        () => RainArt(at, down, 1, rotation: facing, clip: 0));
                    ScheduleContact(lands, ActiveInArea, () =>
                    {
                        RainImpact(waveUse, at, new(VaalRainOfArrowsEffect, radius));
                        RainArt(at, impact, 1, radius);
                    });
                }
            }
        }

        internal bool ScheduleVaalRainOfArrows(
            (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, ushort sequence, double releaseAt, Func<bool> current, VaalUseReservation paid)
        {
            using var mutation = ProjectileMutation(Player, advance: false);
            if (!Active || !current() || !paid.Executed) return false;
            var area = Player.Area;
            var source = SupportedSkill(Player, gem.Id);
            int variation = SentSkillStat(Player, gem.Id, Stat.SkillArtVariation, gem.Effect)
                ?? SkillArtBase.Variation(SkillsFor(Player), gem.Effect, WornSkillArt(Player, gem.Gem),
                    source.Stats.GetValueOrDefault(Stat.SkillArtVariation));
            var sacrifice = new SacrificeUse(Player, gem.Id, gem.Effect, gem.Gem);
            var critical = paid.CriticalRoll ?? CaptureSkillCriticalRoll(Player, gem.Id);
            bool ActiveInArea() => Active && Player.PlayerLife > 0 && ReferenceEquals(Player.Area, area)
                && paid.Epoch == Player.ProjectileEpoch;
            bool ReleaseCurrent() => ActiveInArea() && current() && sacrifice.Current
                && SameTriggerSource(source, SupportedSkill(Player, gem.Id));
            ScheduleContact(ProjectileRuntime.Time(releaseAt), ReleaseCurrent, () =>
                ReleaseVaalRainOfArrows(gem, aim, sequence, ActiveInArea, source,
                    CharacterPlayerStats(Player), critical, paid.PactDamageMore, sacrifice, artVariation: variation));
            return true;
        }
    }
}
