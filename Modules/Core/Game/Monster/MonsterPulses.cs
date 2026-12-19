using GameServer.Core;
using GameServer.Core.World;

public static partial class Game
{
    // A released wave belongs to the area. Its first target may walk out or
    // leave while the attack continues to reach other party members.
    internal abstract class MonsterAreaWave
    {
        internal int Impact { get; init; }
        internal (int X, int Y) Tip { get; init; }
        internal abstract bool Reached(object target, (int X, int Y) at);
        protected abstract bool Advance(double elapsed, out bool last);

        internal void Release(Player player, uint id, SpawnedMonster m, MonsterAttack attack,
            ushort seq, (int X, int Y) from)
        {
            var area = player.Area;
            var frames = player.Frames;
            var initial = AreaPlayers(player).ToArray();
            var struck = new HashSet<uint>();
            bool Active() => CurrentGameRules && !StagedAttack.HeldGeneral(m) && !m.Dead && m.Life > 0
                && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m);

            async Task Hit(Player[] peers, bool last)
            {
                foreach (var peer in peers)
                {
                    if (!Active()) return;
                    await MonsterPeerAreaHit(peer, area, id, m, attack, from, 0, seq, hitOnce: struck, covers: Reached);
                    if (last && Impact > 0 && Active())
                        await MonsterPeerAreaHit(peer, area, id, m, attack, Tip, Impact, seq, hitOnce: struck);
                }
            }

            long started = area.Frame;
            Task pass = Advance(0, out bool done) ? Hit(initial, done) : Task.CompletedTask;
            if (done) return;
            area.Callbacks.Every(started, 1, timer =>
            {
                if (!Active()) { timer.Cancel(); return; }
                if (!pass.IsCompleted || !Advance((area.Frame - started) * FrameSeconds, out bool last)) return;
                if (last) timer.Cancel();
                pass = Hit(frames.Running ? frames.Players() : initial, last);
            }, source: CombatLifetime);
        }
    }

    // ExpandingPulse 1419d8e30 fixes the centre at contact. 1419d9070
    // counts down each stage interval and 1419d90f0 remembers every target hit.
    internal sealed class MonsterPulse : MonsterAreaWave
    {
        internal const int Architect = 9495, Viper = 9497;
        internal static bool Applies(int? effect) => effect is Architect or Viper;

        static ClientRow Profile(SkillCatalog catalog, int effect) =>
            ClientTables.Table("ExpandingPulse").By("IntId")[catalog.BehaviourVariation(effect)].Single();

        internal static MonsterAttack Attack(SkillCatalog catalog, MonsterCatalog.Variety variety, int effect, MonsterAttack raw)
        {
            var clip = catalog.MonsterContact(variety.Id, effect == Architect ? "SpellAreaOfEffect" : "SpellAreaOfEffectFire", 0);
            int reach = Profile(catalog, effect).Ints("__col2").Max();
            return raw with
            {
                Ranged = true, Range = reach, AreaRadius = reach, AreaHitsAllPlayers = true,
                AreaAtSelf = effect == Architect, Projectile = null,
                Release = clip is { ContactFraction: double at } ? new(clip.Animation, at, clip.Point, false) : null,
            };
        }

        readonly int[] distances;
        readonly double[] intervals;
        readonly (int X, int Y) centre;
        readonly bool ring;
        int index, inner, outer;
        double next;

        internal MonsterPulse(SkillCatalog catalog, SpawnedMonster m, int effect, (int X, int Y) centre)
        {
            this.centre = centre;
            var profile = Profile(catalog, effect);
            int scale = 100 + MonsterRadiusPercent(catalog, effect, m.Level, m.Effects);
            distances = profile.Ints("__col2");
            for (int i = 0; i < distances.Length; i++) distances[i] = distances[i] * scale / 100;
            intervals = profile.Reals("__col3");
            ring = profile.Bool("__col7");
            next = intervals[0];
        }

        protected override bool Advance(double elapsed, out bool last)
        {
            last = false;
            if (elapsed < next) return false;
            int x = distances[index], y = ring ? distances[index + 1] : 0;
            (inner, outer) = (Math.Min(x, y), Math.Max(x, y));
            last = ++index == intervals.Length;
            if (!last) next += intervals[index];
            return true;
        }

        // 1419dfc70 tests a filled circle. 1419e1cc0 intersects the target's
        // collision radius with the interval between two successive radii.
        internal override bool Reached(object target, (int X, int Y) at)
        {
            int size = target is SpawnedMonster m ? Math.Max(0, LivingCollision.Size(m)) : LivingCollision.PlayerSize;
            int min = Math.Max(0, inner - size), max = outer + size;
            int dx = at.X - centre.X, dy = at.Y - centre.Y, distance = dx * dx + dy * dy;
            return min * min <= distance && distance <= max * max;
        }
    }
}
