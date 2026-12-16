using GameServer.Core.Projectiles;
using GameServer.Core.World;
using Ailment = MonsterElementalAilments.Kind;

namespace GameServer.Modules.Mercenary;

/// <summary>What a Mercenary's melee strike makes where it hits, as the 3.29 gems do: the client draws none of it for a
/// server-run actor, so the server flies the projectiles and shows the areas.</summary>
public sealed partial class MercenaryModule
{
    // The rows the players' skills fly (Game: ProjectileSkills, WildStrike), which the Mercenary variants share.
    const string FrostBladesShot = "Metadata/Projectiles/IceStrikeProjectileNew";
    const string WildStrikeColdWave = "Metadata/Projectiles/ElementalStrikeColdProjectile";
    // MiscAnimated ElementalStrikeFireBlast, ElementalStrikeLightningBeamHit and ElementalHitAoe{Fire,Cold,Lightning}.
    const string WildStrikeFireArt = "Metadata/Effects/Spells/elemental_strike/fire/fire_explode.ao";
    const string WildStrikeBeamHitArt = "Metadata/Effects/Spells/elemental_strike/lightning/lightning_impact.ao";
    static readonly string[] ElementalHitArt =
    [
        "Metadata/Effects/Spells/elemental_hit_new/fire/aoe/elehit_fire_aoe.ao",
        "Metadata/Effects/Spells/elemental_hit_new/ice/aoe/elehit_ice_aoe.ao",
        "Metadata/Effects/Spells/elemental_hit_new/light/aoe/elehit_light_aoe.ao",
    ];
    static readonly DamageType[] StrikeElements = [DamageType.Fire, DamageType.Cold, DamageType.Lightning];
    static readonly uint[] ElementalHitBans =
        [Stat.ElementalHitCannotRollFireDamage, Stat.ElementalHitCannotRollColdDamage, Stat.ElementalHitCannotRollLightningDamage];
    // Wild Strike's fire explosion and its beam's reach (Game.ReleaseWildStrike: radius 24, chain range 45).
    const double WildStrikeFireRadius = 24, WildStrikeBeamRange = 45;
    // Molten Strike's balls: base radius 9 (GatewayProjectileSkillProfiles).
    const double MoltenStrikeBallRadius = 9;

    /// <summary>Wild Strike rolls one of the three elements per use, not the one it rolled last (Game.SelectWildStrikeElement).</summary>
    static DamageType RollWildStrikeElement(Player player, CompanionRuntime comp)
    {
        var pool = StrikeElements.Where(e => e != comp.StrikeElement).ToArray();
        return pool[AreaRng(player).Next(pool.Length)];
    }

    static bool CompanionHasColdAilment(SpawnedMonster target, double now) =>
        target.Ailments.Magnitude(Ailment.Chill, now) > 0 || target.Ailments.Magnitude(Ailment.Freeze, now) > 0;

    bool StrikeFollowUpLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        SpawnedMonster target, (int X, int Y) at, double now, bool hadColdAilment = false, bool landedMelee = false)
    {
        int effect = pending.Skill.Effect;
        string? active = effect == 1511 ? "lightning_strike" : SkillPoisonStats.ActiveSkillId(effect);
        if (active is not ("frost_blades" or "lightning_strike" or "molten_strike" or "vaal_molten_strike" or "wild_strike" or "elemental_hit"))
            return false;
        var catalog = SkillsFor(player);
        byte level = comp.Mercenary.Level;
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        var baseAttack = UnscaledBaseAttack(comp, effect, pending.Skill.Attack);
        var from = comp.Monster.Walk.Position(now);
        double AreaScale() => EvaluateForEffectLocked(player, comp, effect, baseAttack, target, now, pending.UseOffHand).AreaScaleFactor;

        switch (active)
        {
            case "frost_blades":
                Volley(Shot(FrostBladesShot), seek: true);
                return true;
            case "lightning_strike":
                // Released from the weapon as it swings, in an arc toward the target (wiki: ~85 degrees).
                Volley(BossKits.ArtShot(catalog, effect, level), fromUser: true);
                return true;
            case "molten_strike" or "vaal_molten_strike":
                if (BossKits.ArtShot(catalog, effect, level) is { } ball)
                    Volley(ball with
                    {
                        Lobbed = true, SpreadRadians = Math.Tau,
                        AreaRadius = MoltenStrikeBallRadius + Get(Stat.ActiveSkillBaseRadiusPlus),
                    }, reach: 15, molten: true);
                return true;
            case "wild_strike":
                WildStrike();
                return true;
            case "elemental_hit":
                ElementalHit();
                return true;
            default:
                return false;
        }

        SkillCatalog.MonsterProjectileInfo? Shot(string metadata) =>
            catalog.Projectile(metadata) is { } row && BossKits.ArtShot(catalog, effect, level) is var art
                ? new(row.Id, row.Speed, false, catalog.ProjectileContactCells(row.Id) ?? 1)
                    { Count = Math.Max(1, art?.Count ?? Get(Stat.BaseNumberOfProjectiles)) }
                : null;

        // The projectiles leave the struck enemy away from the Mercenary (or, fromUser, the Mercenary toward it), over the
        // gem's spread, and pass through it. seek: each flies at a different enemy inside the spread and resolved projectile
        // range, nearest first, the rest spread evenly (Game.FrostBladesVolley).
        void Volley(SkillCatalog.MonsterProjectileInfo? shot, double reach = 0, bool fromUser = false, bool seek = false,
            string? art = null, bool molten = false)
        {
            if (shot is null) return;
            if (reach <= 0) reach = SystemSettings.Default.ProjectileMaximumRangeCells;
            int degrees = Get(Stat.TotalProjectileSpreadAngleOverride) is > 0 and var total ? total : Get(Stat.FixedProjectileSpread);
            double half = degrees * Math.PI / 360;
            if (!shot.Lobbed && degrees > 0) shot = shot with { SpreadRadians = degrees * Math.PI / 180 };
            double dx = at.X - from.X, dy = at.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.5) (dx, dy, length) = (1, 0, 1);
            var origin = fromUser ? from : at;
            var aim = ((int)Math.Round(origin.X + dx / length * reach), (int)Math.Round(origin.Y + dy / length * reach));
            double heading = Math.Atan2(dy, dx);
            Func<int, double, double[]>? angles = !seek || half <= 0 ? null : (count, seekRange) =>
            {
                double Offset((int X, int Y) p) =>
                    p.X == origin.X && p.Y == origin.Y
                        ? 0
                        : Math.IEEERemainder(Math.Atan2(p.Y - origin.Y, p.X - origin.X) - heading, Math.Tau);
                var toward = player.Area.MonstersNear(origin, seekRange)
                    .Where(e => e.Key != pending.TargetId && MinionMayTarget(e.Value))
                    .Select(e => e.Value.Walk.Position(now))
                    .Where(p => Dist(origin, p) <= seekRange)
                    .OrderBy(p => Dist(origin, p))
                    .Select(Offset)
                    .Where(a => Math.Abs(a) <= half).Take(count).ToList();
                int free = count - toward.Count;
                for (int i = 0; i < free; i++) toward.Add(free == 1 ? 0 : -half + 2 * half * i / (free - 1));
                return [.. toward];
            };
            // The balls land around the struck enemy as the player's do, so near ones hit it (MoltenStrikeGeometry).
            (ProjectileVector[], double[], double) Balls(int count)
            {
                var start = ProjectileSession.Vector(origin);
                int Stats(uint key) => Get(key) + comp.Computed.StatValues.GetValueOrDefault(key);
                var (min, max) = MoltenStrikeGeometry.DistanceBounds((int)Math.Round(AreaScale() * 100) - 100,
                    Stats(Stat.ProjectileSpeedPlusPct), Stats(Stat.ChainingRangePlusPct));
                double clip = (catalog.Clips(shot.Metadata)?.Flight?.Ms ?? MoltenStrikeGeometry.DefaultClipSeconds * 1000) / 1000.0;
                int animation = MoltenStrikeGeometry.EffectiveAnimationSpeedPct(Stats(Stat.MoltenStrikeProjectileAnimationSpeedPlusPct), count);
                var targets = new ProjectileVector[count];
                var speeds = new double[count];
                for (int i = 0; i < count; i++)
                    (targets[i], speeds[i]) = MoltenStrikeGeometry.SampleBall(start, new(dx, dy), min, max, clip, animation, AreaRng(player));
                return (targets, speeds, clip / Math.Max(0.01, 1 + animation / 100.0));
            }
            // The follow-up is a projectile of the skill: its supports' projectile terms apply (Evaluate: isProjectile).
            LaunchCompanionProjectileLocked(player, comp, effect, baseAttack with { Projectile = shot }, shot, origin, aim, now,
                pending.UseOffHand, useOverrideBase: true, excludeTarget: molten ? 0 : pending.TargetId, volleyAngles: angles,
                flightVisual: art, landings: molten ? Balls : null, sequence: pending.Sequence,
                ignoreProjectileEvasion: effect == 1511 && landedMelee);
        }

        void WildStrike()
        {
            // The follow-up is not a melee hit (Game.WildStrikeDamageSource drops the type for the player's).
            var followUp = baseAttack with { Ranged = true };
            switch (comp.StrikeElement)
            {
                case DamageType.Cold:
                    Volley(Shot(WildStrikeColdWave));
                    break;
                case DamageType.Fire:
                {
                    double radius = WildStrikeFireRadius * AreaScale();
                    ApplyCompanionAreaDamageLocked(player, comp, effect, followUp, at, radius, now, pending.UseOffHand,
                        useOverrideBase: true, excludeTarget: pending.TargetId, sequence: pending.Sequence);
                    PresentAreaImpact(player, WildStrikeFireArt, from, at, radius);
                    break;
                }
                case DamageType.Lightning:
                {
                    var offence = EvaluateForEffectLocked(player, comp, effect, baseAttack, target, now, pending.UseOffHand);
                    int chains = Math.Clamp(Get(Stat.AdditionalBeamOnlyChains) + offence.AdditionalChains, 0, 12);
                    var session = ProjectilesFor(player);
                    var seen = new HashSet<uint> { pending.TargetId };
                    var centre = at;
                    for (int i = 0; i <= chains; i++)
                    {
                        (uint Id, SpawnedMonster Monster, (int X, int Y) At)? next = null;
                        double best = double.MaxValue;
                        foreach (var (id, enemy) in player.Area.MonstersNear(centre, WildStrikeBeamRange + 4))
                        {
                            if (seen.Contains(id) || !MinionMayTarget(enemy)) continue;
                            var enemyAt = enemy.Walk.Position(now);
                            double d = Dist(centre, enemyAt);
                            if (d <= WildStrikeBeamRange && d < best && session.TraceTerrain(ProjectileSession.Vector(centre),
                                ProjectileSession.Vector(enemyAt)) is null) (best, next) = (d, (id, enemy, enemyAt));
                        }
                        if (next is not { } beam) break;
                        seen.Add(beam.Id);
                        var hit = EvaluateForEffectLocked(player, comp, effect, followUp, beam.Monster, now, pending.UseOffHand, useOverrideBase: true);
                        CommitCompanionSingleHitLocked(player, comp, beam.Id, beam.Monster, hit, now, isProjectile: false,
                            sequence: pending.Sequence);
                        PresentAreaImpact(player, WildStrikeBeamHitArt, centre, beam.At, 6);
                        centre = beam.At;
                    }
                    break;
                }
            }
        }

        // Elemental Hit deals its damage in an area around the enemy it hits, wider when that enemy has an ailment of its
        // element (wiki 3.29: 80% more area radius against an enemy with an ailment of the chosen element).
        void ElementalHit()
        {
            var allowed = Enumerable.Range(0, 3).Where(i => Get(ElementalHitBans[i]) == 0).ToArray();
            if (allowed.Length == 0) return;
            // shortcut: an Elemental Hit that may roll several elements shows one at random here, while its damage keeps
            // the kit's conversion; only the cold-only Mercenary variant is in a build today.
            int element = allowed[AreaRng(player).Next(allowed.Length)];
            double radius = (BossKits.AreaRadius(catalog, effect, level) ?? 14) * AreaScale();
            bool ailing = element switch
            {
                0 => target.Ignites.IgnitedAt(now),
                1 => effect == 290 ? hadColdAilment : CompanionHasColdAilment(target, now),
                _ => target.Ailments.Magnitude(Ailment.Shock, now) > 0,
            };
            if (ailing && Get(Stat.ElementalHitAreaOfEffectPlus100PctFinalVsEnemyWithAssociatedAilment) != 0) radius *= 1.8;
            ApplyCompanionAreaDamageLocked(player, comp, effect, baseAttack, at, radius, now, pending.UseOffHand,
                useOverrideBase: true, excludeTarget: pending.TargetId, sequence: pending.Sequence,
                intimidatingExert: pending.IntimidatingExert);
            PresentAreaImpact(player, ElementalHitArt[element], from, at, radius);
        }
    }
}
