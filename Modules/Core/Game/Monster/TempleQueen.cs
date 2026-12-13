using GameServer.Core;

public static partial class Game
{
    /// <summary>AtziriIncursion. Her custom actions have neither a generic projectile art variation
    /// nor a generic area radius. A fallback ranged hit would turn even Flameblast into an arrow.</summary>
    internal static class TempleQueen
    {
        public const int Row = 3449;
        const string Center = "Metadata/Terrain/EndGame/MapAtziri/Objects/ArenaCenter";
        const string Spear = "Metadata/Projectiles/AtziriSpear";

        static readonly Dictionary<string, string?> StormArt = ClientTables.TableOrEmpty("MiscAnimated")
            .Where(r => r.Text("Id") is "AtziriStormCallSigil" or "AtziriStormCallImpact"
                or "AtziriEmpoweredStormCallSigil" or "AtziriEmpoweredStormCallImpact")
            .ToDictionary(r => r.Text("Id")!, r => r.Text("AOFile"));

        public static MonsterAttack? Shape(Player player, MonsterCatalog.Variety variety, int effect, byte level,
            MonsterAttack attack, Func<uint, int> get)
        {
            var catalog = SkillsFor(player);
            if (effect is 3397 or 3398 && catalog.Projectile(Spear) is { } row)
            {
                // AtziriSpearThrow and its empowered version select Animation 40 and 78 respectively.
                var spear = new SkillCatalog.MonsterProjectileInfo(row.Id, row.Speed, false, catalog.ProjectileContactCells(row.Id) ?? 2)
                    { AnimationKey = effect == 3397 ? "Throw" : "BarrageFireMain" };
                return attack with { Ranged = true, Projectile = spear, ReleaseEffect = effect,
                    Release = MonsterReleaseFor(player, variety, effect, level, spear) };
            }
            if (effect is 3387 or 3389 && get(Stat.BaseSkillEffectDuration) is > 0 and var duration)
            {
                // The action plays only the cast live. Both MiscAnimated impacts are drawn at radius
                // 125 (11.5 cells). [ESTIMATE] use the closest whole cell for the hit.
                string art = effect == 3387 ? "AtziriStormCall" : "AtziriEmpoweredStormCall";
                return attack with { AreaRadius = SkillArea.Radius(12, get, spell: true), AreaHitsAllPlayers = true,
                    Projectile = null, Strike = new(duration / 1000d, StormArt.GetValueOrDefault(art + "Sigil"),
                        StormArt.GetValueOrDefault(art + "Impact"), StormCallImpactArtSeconds, StrikesTogether: false) };
            }
            if (effect is 3392 or 3395)
            {
                // The two native charge counters cap at 6 and 10, matching Atziri.act. [ESTIMATE]
                // use the ordinary monster Flameblast radius per stage where the skill omits it.
                int stages = effect == 3392 ? 6 : 10;
                double factor = 1 + stages * get(Stat.ChargedBlastSpellDamagePlusPctFinalPerStack) / 100d;
                return attack with { AreaRadius = SkillArea.Radius(2 + 3 * (stages - 1), get, spell: true),
                    Damage = attack.Damage.Scale(factor), Projectile = null, AreaHitsAllPlayers = true };
            }
            return null;
        }

        public static async Task Cast(Player player, uint id, SpawnedMonster queen, MonsterAttack attack, int action,
            ushort sequence, (int X, int Y) from, (int X, int Y) aim, double start, double seconds)
        {
            string pool = attack.Effect switch
            {
                3398 => "BarrageFireMain", 3387 => "SpellAreaOfEffectLightning", 3389 => "SpellBuffLightning",
                3392 => "SpellAreaOfEffectFire", _ => "SpellBuffFire",
            };
            if (SkillsFor(player).MonsterContact(queen.Variety!.Id, pool, sequence) is not { Contacts.Count: > 0, LengthMs: > 0 } clip) return;
            var contacts = clip.Contacts;
            double At(int i) => start + seconds * contacts[i].Ms / clip.LengthMs;
            if (attack.Effect == 3398 && attack.Projectile is { } spear)
            {
                // One spear per contact, starting 12 cells out, aimed 120 cells away. The native
                // empowered action turns by pi/17 at each release, halfway between the two middle shots.
                double face = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
                for (int i = 0; i < contacts.Count; i++)
                {
                    double angle = face + (i - (contacts.Count - 1) * .5) * Math.PI / 17;
                    var (y, x) = Math.SinCos(angle);
                    (int, int) Point(int n) => (from.X + (int)(x * n), from.Y + (int)(y * n));
                    double at = player.Connection.LockstepClient ? LockstepShotAt(start, At(i) - start) : At(i);
                    LaunchMonsterProjectile(player, id, queen, attack, spear, action, Point(120), at, sequence, releasedFrom: Point(12));
                }
                return;
            }
            var arena = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == Center);
            var center = arena is null ? from : (arena.X, arena.Y);
            if (attack.Strike is { } strike)
            {
                bool empowered = attack.Effect == 3389;
                double due = 0;
                for (int i = 0; i < contacts.Count; i++)
                {
                    if (!await WaitMonsterActionTime(player, id, queen, action, At(i))) return;
                    // A strike arms the next active sigil for 80 ms (empowered 125 ms).
                    if (StormPoint(player, center, id, sequence, i + 1, empowered) is not { } point) continue;
                    due = due == 0 ? At(i) + strike.Seconds : due + (empowered ? .125 : .08);
                    await PlaceMonsterMarker(player, id, queen, attack,
                        strike with { Seconds = Math.Max(.01, due - AreaTime(player)) }, point);
                }
                return;
            }
            // Snapshot targets before wind-up so a player can leave the indicated circle.
            // Empowered Flameblast includes Atziri and up to six players within 120 of ArenaCenter.
            var targets = new HashSet<(int X, int Y)>();
            if (attack.Effect == 3395)
            {
                targets.Add(from);
                foreach (var p in AreaPlayers(player))
                {
                    if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || !ReferenceEquals(p.Area, player.Area)) continue;
                    var at = p.Walk.Position(start);
                    if (Dist(at, center) <= 120) targets.Add(at);
                    if (targets.Count == 7) break;
                }
            }
            else targets.Add(aim);
            var area = player.Area;
            double radius = attack.AreaRadius * queen.Effects.AreaScaleFactor;
            double end = At(contacts.Count - 1);
            string impact = attack.Effect == 3395 ? MonsterFlameblastExplodeLargeArt : MonsterFlameblastExplodeMediumArt;
            List<((int X, int Y) At, uint Id)> rings = [];
            bool fired = false;
            try
            {
                foreach (var at in targets)
                {
                    double left = Math.Max(.01, end - AreaTime(player));
                    uint ring = await SpawnMonsterAreaEffect(player, area, id, queen, at,
                        MonsterFlameblastTargetArt, radius / contacts.Count, left + .5, radius, left);
                    if (ring != 0) rings.Add((at, ring));
                }
                if (!await WaitMonsterActionTime(player, id, queen, action, end)) return;
                fired = true;
                foreach (var ring in rings)
                {
                    await FinishMonsterAreaEffect(player, area, ring.Id, ring.At, impact, radius, ChargedBlastImpactArtSeconds);
                    await MonsterAreaHit(player, id, queen, attack, action, ring.At, radius, sequence);
                }
            }
            finally
            {
                if (!fired)
                    foreach (var ring in rings) await FinishMonsterAreaEffect(player, area, ring.Id, null, null, 0, 0);
            }
        }

        // The unmodified action seeds [sequence, action index, one-based contact, actor ID].
        // It draws Y first and retries blocked cells five times around the room's authored center.
        static (int X, int Y)? StormPoint(Player player, (int X, int Y) center, uint id, ushort sequence, int contact, bool empowered)
        {
            var rng = new AnimationVariantSelector.NativeRandom([sequence, 0, (uint)contact, id]);
            int range = empowered ? 55 : 70;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                int y = center.Y + rng.Uniform(-range, range), x = center.X + rng.Uniform(-range, range);
                if (player.Layout.WalkableFor(x, y, 0) && !player.Barrier.Contains((x, y))) return (x, y);
            }
            return null;
        }
    }
}
