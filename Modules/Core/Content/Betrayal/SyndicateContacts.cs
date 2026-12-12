using GameServer.Core;
using GameServer.Core.Projectiles;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // An unshaped ranged spell would use the ordinary hidden-arrow hit test.
    // Take ownership only after the AI admits a member's actual cast.
    internal static bool OwnContact(Player player, uint id, SpawnedMonster body, MonsterAttack attack)
    {
        if (body.LifePhases == null || body.SwingGeneration is not int action || action != body.ActionGeneration) return false;
        return body.Variety?.Row switch
        {
            7394 when attack.Effect == 8533 => FrostBlast(player, id, body, attack, action),
            7354 or 7355 when attack.Effect is 10083 or 4456 or 1832 => Volley(player, id, body, attack, action),
            7354 or 7355 when attack.Effect is 10086 or 10089 or 9317 or 9318 => Slam(player, id, body, attack, action),
            _ => false,
        };
    }

    static bool FrostBlast(Player player, uint id, SpawnedMonster body, MonsterAttack attack, int action)
    {
        double start = body.SwingOrderedAt, duration = body.BusyUntil - start - player.LockstepActionTail;
        var catalog = SkillsFor(player);
        if (duration <= 0 || !double.IsFinite(duration)
            || catalog.MonsterContact(body.Variety!.Id, "SpellProjectileCold", body.Sequence)?.ContactFraction is not double contact)
            return false;
        var shape = Geometry(catalog, 8533);
        var from = body.Walk.Position(start);
        var aim = player.Walk.Position(start);
        var instance = player.Instance;
        double due = start + duration * contact + shape.Int("__col3") / 1000d;
        SendAfter(player, Math.Max(0, due - AreaTime(player)), async () =>
        {
            if (!ReferenceEquals(player.Instance, instance) || !MonsterActionCurrent(player, id, body, action)) return;
            int length = (int)(shape.Int("__col6") * body.Effects.AreaScaleFactor);
            int width = (int)(shape.Int("__col7") * body.Effects.AreaScaleFactor);
            foreach (var peer in Clients(player))
                await ArenaHazards.Hit(peer, id, body, attack with { AreaRadius = width / 2d },
                    pos => InWave(from, aim, pos, length, width),
                    () => !body.Dead && body.ActionGeneration == action && body.Hostile && ReferenceEquals(peer.Instance, instance));
        });
        return true;
    }

    // The zero-time contacts on ReaperSlam and BoneSlam start animated effects.
    // The hits are the contact events on MiscAnimated 2715 and 2717.
    static bool Slam(Player player, uint id, SpawnedMonster body, MonsterAttack attack, int action)
    {
        var catalog = SkillsFor(player);
        int effect = attack.Effect!.Value;
        double start = body.SwingOrderedAt, duration = body.BusyUntil - start - player.LockstepActionTail;
        if (duration <= 0 || !double.IsFinite(duration)) return false;
        double delay = effect switch
        {
            9317 => 1.45915,
            9318 => 1.4265,
            _ => duration * (catalog.MonsterContact(body.Variety!.Id, SkillCatalog.EffectAnimationName(effect)!,
                body.Sequence)?.ContactFraction ?? .5),
        };
        double radius = attack.AreaRadius > 0 ? attack.AreaRadius : MonsterMortarRadius();
        radius *= body.Effects.AreaScaleFactor;
        var aim = player.Walk.Position(start);
        var instance = player.Instance;
        var hit = attack with { AreaRadius = radius };
        double factor = DamageToMinions(catalog, effect, body.Level);
        SendAfter(player, Math.Max(0, start + delay - AreaTime(player)), async () =>
        {
            if (!ReferenceEquals(player.Instance, instance) || !MonsterActionCurrent(player, id, body, action)) return;
            foreach (var peer in Clients(player))
                await ArenaHazards.Hit(peer, id, body, hit, pos => Distance(pos, aim) <= radius,
                    () => !body.Dead && body.Hostile && body.ActionGeneration == action && ReferenceEquals(peer.Instance, instance), factor);
        });
        return true;
    }

    // The upward clip has sixteen releases. The fire clip has three, and
    // raise_skeleton_epic_01 has twelve before its separate trigger event.
    // GeometryProjectiles owns Unearth's artwork, not SharedProjectile.
    static bool Volley(Player player, uint id, SpawnedMonster body, MonsterAttack attack, int action)
    {
        var catalog = SkillsFor(player);
        int effect = attack.Effect!.Value;
        ushort sequence = body.Sequence;
        double start = body.SwingOrderedAt, duration = body.BusyUntil - start - player.LockstepActionTail;
        if (duration <= 0 || !double.IsFinite(duration)
            || catalog.MonsterContact(body.Variety!.Id, SkillCatalog.EffectAnimationName(effect)!, sequence)
                is not { LengthMs: > 0, Contacts.Count: > 0 } clip) return false;
        var from = body.Walk.Position(start);
        var aim = player.Walk.Position(start);
        var origin = ProjectileSession.Vector(from);
        var target = ProjectileSession.Vector(aim);
        var stats = catalog.EffectStats(effect, catalog.MaxLevelAt(effect, body.Level));
        int Get(uint key) => stats.FirstOrDefault(s => s.Item1 == key).Item2;
        SkillCatalog.MonsterProjectileInfo? shot;
        if (effect == 1832) shot = MemberSkills.GeometryShot(catalog, effect);
        else if (catalog.Projectile("Metadata/Projectiles/CatarinaCarpetMortarProjectile") is { } art)
        {
            shot = new(art.Id, art.Speed, true, catalog.ProjectileContactCells(art.Id) ?? 2)
            {
                LandingArt = ClientTables.Table("MiscAnimated")[2690].Text("AOFile"),
                AreaRadius = MonsterMortarRadius() * body.Effects.AreaScaleFactor,
                SpreadRadians = 0,
            };
            target -= (target - origin).Unit * Math.Min(Get(Stat.MortarDistanceInFrontOfTarget), (target - origin).Length);
        }
        else return false;
        if (shot == null) return false;
        var hit = attack with { Projectile = shot };
        // One visual for the party. Each player's session resolves its own
        // contacts using the same ordered aim, release clock and scatter seed.
        var instance = player.Instance;
        var sessions = Clients(player).Where(c => c.PlayerLife > 0 && !InGracePeriod(c)).Select(ProjectilesFor).ToArray();
        foreach (var session in sessions) session.Advance();
        int spread = Get(Stat.ProjectileSpreadRadius), min = Get(Stat.ProjectileMinimumRange);
        for (int i = 0; i < clip.Contacts.Count; i++)
        {
            long at = ProjectileRuntime.Time(start + duration * clip.Contacts[i].Ms / clip.LengthMs);
            var point = effect == 1832
                ? origin + (target - origin).Unit.Rotate(Math.Tau * i / (clip.Contacts.Count * shot.Count)) * Math.Max(1, attack.Range)
                : MonsterMortarTarget(origin, origin, target, min, spread, sequence, id, i);
            var cell = ((int)Math.Round(point.X), (int)Math.Round(point.Y));
            foreach (var session in sessions)
            {
                bool hidden = session != sessions[0];
                session.Schedule(at, () => ReferenceEquals(session.Player.Instance, instance) && body.Hostile
                    && !body.ScriptHeld && MonsterActionCurrent(session.Player, id, body, action),
                    () => MonsterProjectileUse(session, id, body, hit, shot, action,
                        orderedAim: cell, sequence: sequence, releasedFrom: from, hideVisual: hidden));
            }
        }
        return true;
    }
}
