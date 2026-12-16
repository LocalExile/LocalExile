using GameServer.Core;
using GameServer.Core.Projectiles;

public static partial class Game
{
    public sealed partial class ProjectileSession
    {
        // A successful contact is known before the runtime selects a continuation. Keep the actual
        // target (it can already be dead at End), then report the observed budget changes.
        Dictionary<long, (ProjectileHitEvent Hit, int Pierced, int Chained)>? contacts;
        HashSet<CastLifecycle>? windups;

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Dictionary<string, int>> projectileRowsByKey = new();

        static Dictionary<string, int> ProjectileRows() =>
            projectileRowsByKey.GetValue(ClientTables.CacheKey, static _ =>
            {
                Dictionary<string, int> rows = new(StringComparer.Ordinal);
                foreach (var row in ClientTables.TableOrEmpty("Projectiles"))
                    if (row.Text("Id") is { } id) rows.TryAdd(id, row.Index);
                return rows;
            });

        CombatSourceContext ProjectileSource(ProjectileEntity p, bool area = false)
        {
            CombatSourceContext source;
            if (p.Use.Payload is ProjectileOffense shot)
            {
                source = shot.Origin;
                if (shot.Effect >= 0 && source.GrantedEffectRow != shot.Effect)
                    source = source with { GrantedEffectRow = shot.Effect, EffectId = SkillsFor(Player).EffectId(shot.Effect) };
                if (shot.SourceSkill != 0) source = source with { SkillId = shot.SourceSkill };
                string actor = shot.FromTotem ? CombatActors.Totem : shot.FromMine ? CombatActors.Mine
                    : shot.FromTrapOrMine ? CombatActors.Trap : source.SourceActor;
                var kind = shot.Secondary ? CombatSourceFlags.Secondary : shot.Spell ? CombatSourceFlags.Spell : CombatSourceFlags.Attack;
                source = source with { SourceActor = actor, Flags = source.Flags | kind };
            }
            else if (p.Use.Payload is MinionProjectileOffense minion)
            {
                source = minion.Origin;
                if (minion.Attack.Effect is int effect)
                    source = source with { GrantedEffectRow = effect, EffectId = SkillsFor(Player).EffectId(effect) };
            }
            else return default;
            return source with { Flags = source.Flags | CombatSourceFlags.Projectile | (area ? CombatSourceFlags.Area : 0) };
        }

        void ReportFlight(ProjectileEvent value, CombatSourceContext source)
        {
            var p = value.Projectile;
            bool spawn = value.Kind == ProjectileEventKind.Spawn;
            if (value.Kind == ProjectileEventKind.End) ResolveContact(p, value.Reason);
            else if (!spawn) return;
            if (spawn ? !GameEvents.ProjectileSpawned.Any : !GameEvents.ProjectileExpired.Any) return;
            string? reason = value.Reason switch
            {
                null => null, ProjectileEndReason.Distance => "range", ProjectileEndReason.Enemy => "hit",
                ProjectileEndReason.Terrain => "terrain", ProjectileEndReason.Lifetime => "expired",
                ProjectileEndReason.Teardown => "area_change", _ => value.Reason.Value.ToString().ToLowerInvariant(),
            };
            var payload = new ProjectileLifecycleEvent(Player, p.Id, source, p.Use.Origin.X, p.Use.Origin.Y,
                p.Use.Aim.X, p.Use.Aim.Y, ProjectileRows().GetValueOrDefault(p.Profile.Id, -1), p.Speed,
                p.PiercesRemaining, p.ChainsRemaining, p.ForksRemaining, value.At / (double)ProjectileRuntime.QuantaPerSecond, reason);
            if (spawn) PublishLifecycle(payload, GameEvents.RunProjectileSpawned);
            else PublishLifecycle(payload, GameEvents.RunProjectileExpired);
        }

        void ResolveContact(ProjectileEntity p, ProjectileEndReason? end)
        {
            if (contacts is null || !contacts.Remove(p.Id, out var pending) || !GameEvents.ProjectileHit.Any) return;
            PublishLifecycle(pending.Hit with
            {
                Pierced = p.EnemiesPierced > pending.Pierced, Chained = p.CompletedChains > pending.Chained,
                Forked = end == ProjectileEndReason.Fork, Destroyed = end is not null,
            }, GameEvents.RunProjectileHit);
        }

        public ProjectileHitResult Hit(ProjectileDamage contact)
        {
            var p = contact.Projectile;
            var source = ProjectileSource(p, contact.IsArea);
            using var scope = new CombatSourceScope(source);
            var target = GameEvents.ProjectileHit.Any && source.ExecutionId != 0
                ? Player.Area.Monsters.GetValueOrDefault(contact.Target.Id) : null;
            var result = CommitContact(contact);
            if (target is null || result != ProjectileHitResult.Hit || !GameEvents.ProjectileHit.Any) return result;
            var hit = new ProjectileHitEvent(Player, p.Id, source, contact.Target.Id, target,
                contact.Position.X, contact.Position.Y, false, false, false, false, contact.At / (double)ProjectileRuntime.QuantaPerSecond);
            if (contact.IsDirectContact) (contacts ??= [])[p.Id] = (hit, p.EnemiesPierced, p.CompletedChains);
            else PublishLifecycle(hit, GameEvents.RunProjectileHit);
            return result;
        }

        internal CastLifecycle? DeferCast(CastLifecycle? cast)
        {
            if (cast is null || !cast.Defer()) return null;
            lock (LevelUpdatesFor(Player).Gate)
            {
                if (Active)
                {
                    (windups ??= []).Add(cast);
                    return cast;
                }
            }
            cast.Finish(false, "area_change");
            return null;
        }

        internal void SettleCast(CastLifecycle? cast, bool released, string? reason = null)
        {
            if (cast is null) return;
            lock (LevelUpdatesFor(Player).Gate) windups?.Remove(cast);
            cast.Finish(released, reason);
        }
    }
}
