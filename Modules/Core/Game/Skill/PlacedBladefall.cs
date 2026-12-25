using GameServer.Core.Projectiles;

public static partial class Game
{
    static bool BladefallEffect(string? effect) => effect is "Bladefall" or "BladefallAltX" or "BladefallAltY";

    public sealed partial class ProjectileSession
    {
        BladefallTrarthusState? placedBladefallBlades;
        BladefallTrarthusState? companionBladefallBlades;
        const string BladefallVolleyArt = "Metadata/Effects/Spells/rain_of_blade_02/bladefall.ao";
        const double BladefallVolleyInterval = .1;
        const int BladefallVolleyGap = 8;

        internal void SchedulePlacedBladefall(PlacedAreaHit placement, (int X, int Y) aim, Func<bool> current)
        {
            var device = placement.Device;
            Runtime.Schedule(Runtime.Now, () =>
            {
                if (!Active || !current()) return;
                bool spellImpale = SkillsFor(Player).EffectId(device.Effect) == "BladefallAltY";
                ReleaseBladefall(device.Skill, device.Effect, device.Own, device.At, aim, current,
                    volley => PlacedAreaDamageLocked(Player, device, volley.At, volley.Radius, ProjectileWorldTime(Player),
                        placement.DamageMore * volley.More, currentSkill: true, spellDamage: true,
                        extraCriticalIncrease: volley.CriticalIncrease, spellImpale: spellImpale));
            });
        }

        internal void ReleaseTotemBladefall(TotemState.Totem totem, (int X, int Y) aim, ushort sequence, Func<bool> current)
        {
            var source = SupportedSkill(Player, totem.SkillId);
            bool impales = SkillsFor(Player).EffectId(source.Effect) == "BladefallAltY";
            ReleaseBladefall(totem.SkillId, source.Effect, source.Stats, totem.At, aim, current,
                volley => TotemNovaLocked(Player, this, totem, volley.At, volley.Radius, sequence,
                    damageMore: volley.More, spellImpale: impales, extraCriticalIncrease: volley.CriticalIncrease));
        }

        public void ReleaseCompanionBladefall(ushort skill, int radius, IReadOnlyDictionary<uint, int> own,
            Func<uint, int> caster, (int X, int Y) from, (int X, int Y) aim, Func<bool> current,
            Action<(int X, int Y), int, double> hit)
        {
            int Own(uint stat) => own.GetValueOrDefault(stat);
            var pattern = new BladefallPattern(
                Math.Clamp(Own(Stat.BladefallNumberOfVolleys) + caster(Stat.BladefallNumberOfVolleys), 0, 64),
                Own(Stat.BladefallBladeLeftInGroundForEveryXVolleys), Own(Stat.MaximumNumberOfBladesLeftInGround),
                radius, false, Own(Stat.BladefallDamagePerStagePlusPctFinal), 0,
                SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), caster, Own),
                BladefallVolleyGap * Math.Max(0, 1 + (Own(Stat.BladefallVolleyGapDistancePlusPct)
                    + caster(Stat.BladefallVolleyGapDistancePlusPct)) / 100d));
            ReleaseBladefall(skill, pattern, from, aim, current, wave => hit(wave.At, wave.Radius, wave.More), companion: true);
        }

        readonly record struct BladefallPattern(int Count, int BladeEvery, int BladeLimit, int Radius, bool Expanding,
            int StageMore, int StageCriticalIncrease, double BladeLifetime, double Spacing)
        {
            public int CriticalIncrease(int volley) => ActorScale.Saturate((long)StageCriticalIncrease * volley);
        }

        readonly record struct BladefallVolley(int Index, (int X, int Y) At, int Radius, double More, int CriticalIncrease);

        BladefallPattern CaptureBladefall(int effect, IReadOnlyDictionary<uint, int> own)
        {
            var caster = CharacterPlayerStats(Player);
            int Own(uint key) => own.GetValueOrDefault(key);
            int Source(uint key) => caster.GetValueOrDefault(key);
            int volleys = Math.Clamp(Own(Stat.BladefallNumberOfVolleys) + Source(Stat.BladefallNumberOfVolleys), 0, 64);
            int bladeEvery = Own(Stat.BladefallBladeLeftInGroundForEveryXVolleys);
            int limit = Own(Stat.MaximumNumberOfBladesLeftInGround);
            int radius = SkillRadius(Player, own, spell: true, effect);
            bool expanding = SkillsFor(Player).EffectId(effect) == "BladefallAltX";
            int stageMore = Own(Stat.BladefallDamagePerStagePlusPctFinal);
            int stageCriticalIncrease = Own(Stat.BladefallCriticalStrikeChancePlusPctPerStage);
            double lifetime = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Source, Own);
            double spacing = BladefallVolleyGap * Math.Max(0, 1 + (Own(Stat.BladefallVolleyGapDistancePlusPct)
                + Source(Stat.BladefallVolleyGapDistancePlusPct)) / 100d);
            return new(volleys, bladeEvery, limit, radius, expanding, stageMore, stageCriticalIncrease, lifetime, spacing);
        }

        void ReleaseBladefall(ushort skill, int effect, IReadOnlyDictionary<uint, int> own,
            (int X, int Y) from, (int X, int Y) at, Func<bool> current, Action<BladefallVolley> hit) =>
            ReleaseBladefall(skill, CaptureBladefall(effect, own), from, at, current, hit);

        long ReleaseBladefall(ushort skill, BladefallPattern pattern, (int X, int Y) from, (int X, int Y) at,
            Func<bool> current, Action<BladefallVolley> hit, bool companion = false)
        {
            var direction = Vector(at) - Vector(from);
            direction = direction.Length > 0 ? direction.Unit : new(1, 0);
            long start = Runtime.Now;
            float angle = (float)Math.Atan2(direction.X, -direction.Y);
            for (int i = 0; i < pattern.Count; i++)
            {
                int volley = i;
                long due = start + ProjectileRuntime.Time(BladefallVolleyInterval * (volley + 1));
                var c = Vector(at) + direction * (volley * pattern.Spacing);
                var centre = (X: (int)Math.Round(c.X), Y: (int)Math.Round(c.Y));
                Runtime.Schedule(due, () =>
                {
                    if (!Active || !current()) return;
                    // The Volleys variant grows after each impact. The widening coefficient is a server estimate.
                    int radius = pattern.Expanding ? (int)Math.Round(pattern.Radius * SkillArea.RadiusMultiplier(8 * volley)) : pattern.Radius;
                    Effect(centre.X, centre.Y, BladefallVolleyArt, ProjectileRuntime.Time(.5), radius);
                    hit(new(volley, centre, radius, Math.Max(0, 1 + (double)pattern.StageMore * volley / 100),
                        pattern.CriticalIncrease(volley)));
                    if (pattern.BladeEvery <= 0 || (volley + 1) % pattern.BladeEvery != 0 || pattern.BladeLifetime <= 0
                        || !Player.Layout.WalkableFor(centre.X, centre.Y, 0) || Player.Barrier.Contains(centre)) return;
                    var blades = companion
                        ? (companionBladefallBlades ??= new(0, 0, skill) { Ended = true })
                        : (placedBladefallBlades ??= new(0, 0, skill) { Ended = true });
                    // The volley hits at its centre, but the blade can land anywhere in its footprint.
                    var landing = centre;
                    var random = AreaRng(Player);
                    for (int attempt = 0; attempt < 8; attempt++)
                    {
                        var candidate = ScatterPlacedPoint(centre, radius, random, uniform: true);
                        if (Dist(centre, candidate) > radius || !Player.Layout.WalkableFor(candidate.X, candidate.Y, 0)
                            || Player.Barrier.Contains(candidate)) continue;
                        landing = candidate;
                        break;
                    }
                    LeaveProjectileBlade(blades, landing, angle, 1, pattern.BladeLimit, due + ProjectileRuntime.Time(pattern.BladeLifetime));
                });
            }
            return start + ProjectileRuntime.Time(BladefallVolleyInterval * pattern.Count);
        }

        void SuspendBladefall((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem spell,
            (int X, int Y) from, (int X, int Y) aim, IReadOnlyList<(int X, int Y)> extraAreas, BladefallPattern pattern,
            double damageMore, double hitAndAilmentMore, int suspendedArt)
        {
            if (pattern.Count <= 0 || SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension
                || CaptureSuspendedAreaSpell(gem.Id, spell, area: true, addedChaos: 0) is not { } snapshot) return;

            int[]? chances = pattern.StageCriticalIncrease == 0 ? null : Enumerable.Range(0, pattern.Count)
                .Select(volley => SupportedCriticalChanceFor(Player, spell, release: false,
                    extraIncrease: pattern.CriticalIncrease(volley), weaponCritical: null, extraBaseCrit: 0,
                    caster: snapshot.HitInputs.Caster)).ToArray();
            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, from, aim, (id, body) =>
            {
                bool Current() => Active && Player.PlayerLife > 0
                    && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(id), body);
                var saved = snapshot with { Actor = id, Origin = from };
                var critical = new SkillCriticalRoll(saved.CriticalExtraRolls, saved.CriticalStable);
                long end = Runtime.Now;
                foreach (var centre in extraAreas.Prepend(aim))
                    end = Math.Max(end, ReleaseBladefall(gem.Id, pattern, from, centre, Current, Impact));
                return Task.FromResult(end);

                void Impact(BladefallVolley volley)
                {
                    var hit = chances is null ? saved : saved with { CriticalChance = chances[volley.Index] };
                    ReplayDelayedMirageHit(gem, hit, volley.At, volley.Radius, critical, Current,
                        damageMore * volley.More, hitAndAilmentMore * suspension.More);
                }
            }, art: suspendedArt);
        }
    }
}
