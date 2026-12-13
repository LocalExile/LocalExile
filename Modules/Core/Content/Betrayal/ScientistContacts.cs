using GameServer.Core;
using GameServer.Core.Projectiles;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // The Fabricator's second GeometrySpell is the mortar's payload. The 1200ms
    // throw_grenade_01 has no contact marker, so retain the ordinary release clock.
    internal static bool ScientistSkill(MonsterCatalog.Variety variety, int effect, string? effectId) =>
        effect != 6947 || variety.Row is not (7466 or 7467) || variety.GrantedEffects?.Contains(9984) != true;

    static bool ScientistContact(Player player, uint id, SpawnedMonster body, MonsterAttack attack, int action)
    {
        double start = body.SwingOrderedAt, duration = body.BusyUntil - start - player.LockstepActionTail;
        if (duration <= 0 || !double.IsFinite(duration)) return false;
        var catalog = SkillsFor(player);
        ushort sequence = body.Sequence;
        switch (body.Variety!.Row, attack.Effect)
        {
            case (7463 or 7464, 2324):
                // BetrayalScientistArc (bolt_01): no chains, no arrow flight.
                if (catalog.MonsterContact(body.Variety.Id, "PowerShot", sequence)?.ContactFraction is not double arc) return false;
                var target = new Recipient(player, body, action);
                SendAfter(player, Math.Max(0, start + duration * arc - AreaTime(player)), () => target.Valid(id, body)
                    ? MonsterContact(player, id, body, target.Action(body), sequence, attack) : Task.CompletedTask);
                return true;
            case (7466 or 7467, 9984) when attack.Projectile is { Lobbed: true } mortar && attack.Damage.IsZero:
                var geometry = Geometry(catalog, 6947);
                if (geometry.Ints("Animation") is not [int art]
                    || ClientTables.Table("MiscAnimated")[art].Text("AOFile") is not { Length: > 0 } ao) return false;
                var blast = BossKits.AttackFor(player, body.Variety, body.Level, 6947, attack.SkillId);
                if (blast.Damage.IsZero) return false;
                var hit = attack with
                {
                    Damage = body.Effects.Hit(blast.Damage, body.Level, blast.SkillPhysicalToFire, blast.SkillPhysicalToCold,
                        blast.SkillPhysicalToLightning),
                    Projectile = mortar with { AreaRadius = geometry.Int("__col6") * body.Effects.AreaScaleFactor, LandingArt = ao },
                };
                var origin = ProjectileSession.Vector(body.Walk.Position(start));
                var aim = ProjectileSession.Vector(player.Walk.Position(start));
                var point = MonsterMortarTarget(origin, origin, aim, mortar.MinimumRange, mortar.SpreadRadius, sequence, id, 0);
                var cell = ((int)Math.Round(point.X), (int)Math.Round(point.Y));
                var sessions = Clients(player).Where(c => c.PlayerLife > 0 && !InGracePeriod(c)).Select(ProjectilesFor).ToArray();
                foreach (var session in sessions) session.Advance();
                double at = start + duration * (attack.Release?.Fraction ?? .5);
                ScheduleShot(sessions, id, body, hit, action, ProjectileRuntime.Time(at), cell, sequence, body.Walk.Position(start));
                return true;
            case (7469, 10070):
                // Stormcell's cast releases the nova, then GeometryAttack 101
                // delays the hit 750 ms. A later pulse can already be winding up.
                if (catalog.MonsterContact(body.Variety.Id, "SpellAreaOfEffect", sequence)?.ContactFraction is not double pulse) return false;
                var shape = Geometry(catalog, 10070);
                var stats = catalog.EffectStats(10070, catalog.MaxLevelAt(10070, body.Level));
                double radius = SkillArea.Radius(shape.Int("__col6"), key => stats.FirstOrDefault(s => s.Item1 == key).Item2,
                    spell: true) * body.Effects.AreaScaleFactor;
                var centre = body.Walk.Position(start);
                var nova = attack with { AreaRadius = radius };
                var minions = DamageToMinions(catalog, 10070, body.Level);
                double release = start + duration * pulse;
                foreach (var peer in Clients(player))
                {
                    var recipient = new Recipient(peer, body, action);
                    SendAfter(peer, Math.Max(0, release - AreaTime(peer)), () =>
                    {
                        if (recipient.Valid(id, body))
                            SendAfter(peer, Math.Max(0, release + shape.Int("__col3") / 1000d - AreaTime(peer)),
                                () => ArenaHazards.Hit(peer, id, body, nova, p => Distance(p, centre) <= radius,
                                    () => recipient.Present(id, body), minions));
                        return Task.CompletedTask;
                    });
                }
                return true;
            default:
                return false;
        }
    }
}
