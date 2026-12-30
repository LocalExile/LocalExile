using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // An unshaped ranged spell would use the ordinary hidden-arrow hit test.
    // Take ownership only after the AI admits a member's actual cast.
    internal static bool OwnContact(Player player, uint id, SpawnedMonster body, MonsterAttack attack)
    {
        // The Ziggurat and standalone variants use the same ACT and spells but
        // do not have the Lair's kneel gate. They never receive a campaign choice.
        if (!body.Hostile || body.SwingGeneration is not int action || action != body.ActionGeneration) return false;
        if (body.Variety?.Row is 7463 or 7464 or 7466 or 7467 or 7469)
            return ScientistContact(player, id, body, attack, action);
        if (body.LifePhases == null && body.Variety?.Row is not (7356 or 7357)) return false;
        return body.Variety?.Row switch
        {
            7382 when attack.Effect == 7988 => Cascade(player, id, body, attack, action),
            7394 when attack.Effect == 8533 => FrostBlast(player, id, body, attack, action),
            7354 or 7355 or 7356 or 7357 when attack.Effect is 10083 or 4456 or 1832 => Volley(player, id, body, attack, action),
            7354 or 7355 or 7356 or 7357 when attack.Effect is 10086 or 10089 or 9317 or 9318 => Slam(player, id, body, attack, action),
            _ => false,
        };
    }

    // A victim dying advances every monster's generation. Keep releases for other
    // party members, as Piety's Arc does. A flinch or new order still cancels
    // the attack, and the victim's epoch prevents it following a resurrection.
    readonly record struct Recipient(Player Player, InstanceState Area, int Epoch, int Release)
    {
        public Recipient(Player player, SpawnedMonster body, int action)
            : this(player, player.Instance, player.IncomingHitEpoch, unchecked(action - body.RecipientDeathInvalidations)) { }

        public int Action(SpawnedMonster body) => unchecked(Release + body.RecipientDeathInvalidations);
        public bool Present(uint id, SpawnedMonster body) => Current(Player) && ReferenceEquals(Player.Instance, Area)
            && Player.IncomingHitEpoch == Epoch && body.Hostile && !body.ScriptHeld && MonsterPresent(Player, id, body);
        public bool Valid(uint id, SpawnedMonster body) => ReferenceEquals(Player.Instance, Area)
            && Player.IncomingHitEpoch == Epoch && body.Hostile && !body.ScriptHeld
            && MonsterActionCurrent(Player, id, body, Action(body));
    }

    static void DelayedHit(Player player, uint id, SpawnedMonster body, MonsterAttack hit, int action, double due,
        Func<(int X, int Y), bool> inside, double minionFactor)
    {
        foreach (var peer in Clients(player))
        {
            if (peer.PlayerLife == 0 || InGracePeriod(peer)) continue;
            var recipient = new Recipient(peer, body, action);
            SendAfter(peer, Math.Max(0, due - AreaTime(peer)), () =>
                ArenaHazards.Hit(peer, id, body, hit, inside, () => recipient.Valid(id, body), minionFactor));
        }
    }

    // EmptyActionBetrayalJanusCascade names the sixteen releases. The geyser
    // (SpawnObject 12 -> MiscObjects 242) has a separate 2s goldenblades AMD
    // with "flames" at 666ms. Tracking the target at each release is inferred.
    static bool Cascade(Player player, uint id, SpawnedMonster body, MonsterAttack attack, int action)
    {
        if (attack.ComboSteps is not { Count: > 0 } steps || steps[0].ChildEffect != 6930) return false;
        var hit = steps[0].ChildAttack;
        double start = body.SwingOrderedAt, duration = body.BusyUntil - start - player.LockstepActionTail;
        if (hit.AreaRadius <= 0 || duration <= 0 || !double.IsFinite(duration)) return false;
        double radius = hit.AreaRadius * body.Effects.AreaScaleFactor;
        double minions = DamageToMinions(SkillsFor(player), 6930, body.Level);
        var recipients = Clients(player).Select(peer => new Recipient(peer, body, action)).ToArray();
        foreach (var step in steps)
            SendAfter(player, Math.Max(0, start + duration * step.Fraction - AreaTime(player)), Release);
        return true;

        async Task Release()
        {
            foreach (var target in recipients)
            {
                var driver = target.Player;
                if (!Current(driver) || !target.Valid(id, body)) continue;
                var at = driver.Walk.Position(AreaTime(driver));
                const string art = "Metadata/Effects/Spells/monsters_effects/League_Betrayal/Janus/geyser_blades.ao";
                var obj = new EffectObject(at.X, at.Y, art);
                var area = driver.Area;
                int epoch = driver.ProjectileEpoch;
                uint marker = driver.Instance.World.TakeObjectId();
                if (!await SendWorldCreate(driver, marker, () => BetrayalWire.Create(marker, EffectObject.TypePath, obj.Blob()),
                    "0x02bb Janus geyser", () => target.Valid(id, body), wake: true, awaitBirth: false)) return;
                // The last blasts resolve after the parent action has finished.
                // An impact belongs to the visible marker, not a new attack order.
                foreach (var peer in recipients)
                    if (peer.Present(id, body)) SendAfter(peer.Player, .666, () => ArenaHazards.Hit(peer.Player, id, body, hit,
                        pos => Distance(at, pos) <= radius, () => peer.Present(id, body), minions));
                RemoveSharedEffectAfter(driver, area, target.Area, epoch, marker, 2);
                return;
            }
        }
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
        double due = start + duration * contact + shape.Int("__col3") / 1000d;
        int length = (int)(shape.Int("__col6") * body.Effects.AreaScaleFactor);
        int width = (int)(shape.Int("__col7") * body.Effects.AreaScaleFactor);
        DelayedHit(player, id, body, attack with { AreaRadius = width / 2d }, action, due,
            pos => InWave(from, aim, pos, length, width), DamageToMinions(catalog, 8533, body.Level));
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
        DelayedHit(player, id, body, attack with { AreaRadius = radius }, action, start + delay,
            pos => Distance(pos, aim) <= radius, DamageToMinions(catalog, effect, body.Level));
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
            ScheduleShot(sessions, id, body, hit, action, at, cell, sequence, from);
        }
        return true;
    }

    static void ScheduleShot(ProjectileSession[] sessions, uint id, SpawnedMonster body, MonsterAttack hit, int action,
        long at, (int X, int Y) cell, ushort sequence, (int X, int Y) from)
    {
        // Claim the visual at release, as the first connection can leave after scheduling.
        int shown = 0;
        var party = new PartyShot();
        foreach (var session in sessions)
        {
            var recipient = new Recipient(session.Player, body, action);
            session.Schedule(at, () => recipient.Valid(id, body),
                () => MonsterProjectileUse(session, id, body, party.For(hit, session.Player), hit.Projectile!,
                    recipient.Action(body),
                    orderedAim: cell, sequence: sequence, releasedFrom: from, hideVisual: Interlocked.Exchange(ref shown, 1) != 0));
        }
    }
}
