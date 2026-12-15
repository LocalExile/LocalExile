using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public sealed partial class ProjectileSession
    {
        // One landing, not one action: several arrows from the same release may cover the same actor.
        internal sealed class Landing(ProjectileSession session, GameArea area, ProjectileUse use, byte index) : IProjectileAreaPreview
        {
            public readonly GameArea Area = area;
            public readonly ProjectileUse Use = use;
            public readonly byte Index = index;
            public readonly Dictionary<ProjectileActorKey, QueuedActionHit> Targets = [];
            Landing? previous;

            public void Begin()
            {
                previous = session.resolving;
                session.resolving = this;
            }

            public void Dispose()
            {
                if (session.resolving == this) session.resolving = previous;
                if (session.landings?.Remove(this) == true) Discard(this);
            }
        }

        HashSet<Landing>? landings;
        List<ProjectileActor>? landingCandidates;
        Landing? resolving;

        // The cluster timer in 0x141ac99c0 can fire its first area immediately. Only later centres
        // have a preview interval. Each uses its own flight's derived byte, including on a return.
        IProjectileAreaPreview? IProjectileWorld.PreviewArea(ProjectileEntity flight, ProjectileAreaRecipe recipe,
            ProjectileVector centre, ProjectileActorKey? excluded) =>
            recipe.Stage == "kinetic-blast"
                ? PrepareLanding(flight.Use, centre, recipe.RadiusForTravel?.Invoke(flight.Distance) ?? recipe.Radius,
                    flight.VolleyIndex, excluded)
                : null;

        // A speculative presentation only. No combat rolls, admission, life loss or kill bookkeeping until Impact.
        internal Landing? PrepareLanding(ProjectileUse use, ProjectileVector at, double radius, int ordinal, long due) =>
            due <= Runtime.Now ? null : PrepareLanding(use, at, radius, ordinal, null);

        Landing? PrepareLanding(ProjectileUse use, ProjectileVector at, double radius, int ordinal, ProjectileActorKey? excluded)
        {
            if (!Active || (uint)ordinal > byte.MaxValue - 2 || use.Emitter.Id != Player.Id
                || use.Payload is not ProjectileOffense { HitPacket: true, Spell: false, Mirage: false,
                    FromTrapOrMine: false, ActionSequence: ushort sequence } shot || sequence == 0xffff) return null;
            byte index = (byte)(2 + ordinal);
            var area = Player.Area;
            var candidates = landingCandidates ??= [];
            candidates.Clear();
            CollectActorsNear(at, radius + 2, Runtime.Now, candidates);
            Landing? landing = null;
            var packet = shot.AreaHit ?? shot.Hit;
            byte code = HitCode(packet);
            ushort flags = ProjectileHitFlags(shot, packet, code, false);
            byte angle = ProjectileAngle((at - use.Origin).Unit);
            var order = HitOrder(Player, use.Emitter.Id);
            foreach (var candidate in candidates)
            {
                if (candidate.Team == use.Team || candidate.Key == excluded
                    || !area.Monsters.TryGetValue(candidate.Key.Id, out var target) || target.WorldHidden || target.Dead) continue;
                var delta = candidate.Position(Runtime.Now) - at;
                double limit = radius + candidate.Radius;
                if (delta.Dot(delta) > limit * limit) continue;
                var hit = new QueuedActionHit(area, use.Emitter.Id, sequence, 0, index, candidate.Key.Id, new(order.Key, order.Hit));
                landing ??= new(this, area, use, index);
                if (landing.Targets.TryAdd(candidate.Key, hit)) hit.Queue(flags, code, angle);
            }
            candidates.Clear();
            if (landing != null) (landings ??= []).Add(landing);
            return landing;
        }

        internal void Land(ProjectileUse use, ProjectileVector at, ProjectileAreaRecipe recipe, Landing? landing)
        {
            var previous = resolving;
            try
            {
                if (!Active || Player.PlayerLife == 0 || landing != null && !ReferenceEquals(Player.Area, landing.Area)) return;
                landing?.Begin();
                if (landing == null) resolving = null;
                RainImpact(use, at, recipe);
            }
            finally
            {
                landing?.Dispose();
                resolving = previous;
            }
        }

        internal bool ConfirmLanding(ProjectileDamage contact, out byte index)
        {
            index = 0;
            if (resolving is not { } landing || !ReferenceEquals(contact.Projectile.Use, landing.Use)
                || !contact.IsArea) return false;
            index = landing.Index;
            if (!landing.Targets.Remove(contact.Target, out var hit)) return false;
            hit.Resolve(true);
            return true;
        }

        static void Discard(Landing landing)
        {
            foreach (var hit in landing.Targets.Values) hit.Resolve(false);
            landing.Targets.Clear();
        }

        void CancelLandings()
        {
            if (landings is null) return;
            foreach (var landing in landings) Discard(landing);
            landings.Clear();
        }
    }

    static byte ProjectileAngle(ProjectileVector direction) =>
        HitAngle((int)Math.Round(direction.X * 1000), (int)Math.Round(direction.Y * 1000));

    static ushort ProjectileHitFlags(ProjectileOffense shot, DamagePacket packet, byte code, bool critical) =>
        (ushort)(0x4000 | HitTypeFlag(code) | (packet[DamageType.Physical].Max > 0 ? 1 : 0)
            | (shot.Spell ? 0 : shot.OffHandWeapon ? 0x0100 : 0x0200) | (critical ? 0x0020 : 0));
}
