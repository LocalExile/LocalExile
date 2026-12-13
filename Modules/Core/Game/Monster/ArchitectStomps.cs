using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal static class ArchitectStomps
    {
        internal const int Fire = 6913, Chaos = 6914, Lightning = 9586;

        internal static bool IsStomp(int effect) => effect is Fire or Chaos or Lightning;

        // The two combo_01 parents use the same clip. Match its positioned chaos event,
        // before the move. The shared name "chaos2" otherwise picks up 6506 from Ruckus.
        internal static IReadOnlyList<MonsterKitHooks.ComboEventBinding>? Bindings(MonsterCatalog.Variety variety, int parent)
        {
            if (parent is not (7932 or 7935) || variety.GrantedEffects is not { } effects) return null;
            if (effects.Contains(Chaos))
                return [new("right", 9109), new("left", 9108), new("chaos", Chaos)];
            if (effects.Contains(Fire))
                return [new("right", 9107), new("left", 9106), new("fire", Fire)];
            // Topotante's shared clip profile names the same 2180ms contact "fire".
            if (effects.Contains(Lightning))
                return [new("right", 9105), new("left", 9104), new("lightning", Lightning), new("fire", Lightning)];
            return null;
        }

        internal static MonsterAttack? Attack(SkillCatalog catalog, MonsterCatalog.Variety variety, byte level,
            int effect, MonsterAttack raw)
        {
            var skill = GolemData.Skill(catalog, effect, level);
            if (effect == Lightning)
            {
                // 9586 has a base multiplier and 75% physical conversion, no flat spell damage.
                // Let normal child scaling apply that conversion once.
                if (Monsters.BaseDamage(variety, level) is not { } weapon) return null;
                var (min, max) = weapon;
                return raw with
                {
                    Damage = DamagePacket.Of(DamageType.Physical, min, max).Scale(skill.Multiplier),
                    Ranged = false, AreaRadius = ImpactRadius, AreaHitsAllPlayers = true, Range = Length + ImpactRadius,
                };
            }
            int radius = MonsterCombos.GuardSector(catalog, effect).Int("__col6");
            double reach = SkillArea.Radius(radius, skill.Stats.GetValueOrDefault, spell: true);
            return raw with { Ranged = false, AreaRadius = reach, AreaAtSelf = effect == Chaos, AreaHitsAllPlayers = true, Range = reach };
        }

        // ArchitectComboStomp: 141b05190 / 141b057a0 collect a 12-wide strip, 141b05620
        // advances it over 150ms, then 141b05390 / 141b08290 exclude those targets from the burst.
        const int Width = 12, Length = 44, ImpactRadius = 30;

        internal sealed class Wave
        {
            readonly ProjectileVector start, direction;
            readonly EviscerateWave strip;
            readonly Dictionary<object, double> candidates = new(ReferenceEqualityComparer.Instance);
            readonly double extent, halfWidth, edge;
            internal readonly double Duration;
            internal readonly int Impact;
            internal readonly (int X, int Y) Tip;
            internal double Fraction;

            internal Wave(SkillCatalog catalog, MonsterAttack attack, double scale, (int X, int Y) from, (int X, int Y) aim)
            {
                start = ProjectileSession.Vector(from);
                direction = (ProjectileSession.Vector(aim) - start).Unit;
                int percent = (int)Math.Floor(100 * scale);
                if (attack.Effect == Fire)
                {
                    var row = MonsterCombos.GuardSector(catalog, Fire);
                    Duration = row.Int("__col3") / 1000d;
                    extent = attack.AreaRadius * percent / 100;
                    edge = Math.Cos(row.Int("__col23") * Math.PI / 360);
                    return;
                }
                Duration = 0.15;
                extent = Length * percent / 100;
                halfWidth = (Width * percent / 100) / 2d;
                Impact = ImpactRadius * percent / 100;
                strip = EviscerateWave.At(direction, extent);
                Tip = (from.X + (int)strip.Tip.X, from.Y + (int)strip.Tip.Y);
            }

            // Fire's GeometryAttack 27 also collects at release but tests the target's
            // live distance against the expanding front (141967dd0 / 1419685d0).
            internal bool Reached(object target, (int X, int Y) at)
            {
                var offset = ProjectileSession.Vector(at) - start;
                double distance = offset.Length;
                if (Fraction == 0)
                {
                    if (Impact == 0 ? distance <= extent && offset.Dot(direction) >= edge * distance
                        : strip.Covers(offset, halfWidth, target is SpawnedMonster m
                            ? Math.Max(0, LivingCollision.Size(m)) : LivingCollision.PlayerSize))
                        candidates[target] = distance;
                    return false;
                }
                if (!candidates.TryGetValue(target, out double original)) return false;
                return Impact == 0 ? distance <= extent * Fraction : Fraction == 1 || original < extent * Fraction;
            }
        }

        // The wave outlives the triggering action and its target. The area owns
        // its clock; each participant resolves the contact in their own context.
        internal static void Release(Player player, uint id, SpawnedMonster m, MonsterAttack attack,
            ushort seq, (int X, int Y) from, (int X, int Y) aim)
        {
            var area = player.Area;
            var frames = player.Frames;
            var initial = AreaPlayers(player).ToArray();
            var wave = new Wave(SkillsFor(player), attack, m.Effects.AreaScaleFactor, from, aim);
            var struck = new HashSet<uint>();

            bool Active() => CurrentGameRules && !m.Dead && m.Life > 0
                && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m);

            async Task Hit(Player[] peers)
            {
                foreach (var peer in peers)
                {
                    if (!Active()) return;
                    await MonsterPeerAreaHit(peer, area, id, m, attack, from, 0, seq, hitOnce: struck, covers: wave.Reached);
                    if (wave.Fraction == 1 && wave.Impact > 0 && Active())
                        await MonsterPeerAreaHit(peer, area, id, m, attack, wave.Tip, wave.Impact, seq, hitOnce: struck);
                }
            }

            long started = area.Frame;
            Task pass = Hit(initial);
            area.Timers.Every(started, 1, timer =>
            {
                if (!Active()) { timer.Cancel(); return; }
                if (!pass.IsCompleted) return;
                wave.Fraction = Math.Min(1, (area.Frame - started) * FrameSeconds / wave.Duration);
                if (wave.Fraction == 1) timer.Cancel();
                pass = Hit(frames.Running ? frames.Players() : initial);
            }, source: CombatLifetime);
        }
    }
}
