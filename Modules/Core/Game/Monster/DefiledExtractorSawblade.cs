using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal static class DefiledExtractorSawblade
    {
        const int Effect = 8883;
        const string StationaryType = "Metadata/Projectiles/DeceleratingProjectilesKitavaStationary";
        const double Windup = .25, Duration = 4, Radius = 4;
        static readonly double[] Contacts = [.086, .362, .638, .914];

        internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
            variety?.Row is 5590 or 5591 && effect == Effect;

        internal static double Cooldown(SkillCatalog catalog, byte level)
        {
            double cd = catalog.CooldownMs(Effect, catalog.MaxLevelAt(Effect, level)) / 1000d;
            return cd > 0 ? cd : 5;
        }

        internal static MonsterAttack? Build(Player player, MonsterCatalog.Variety variety, byte level,
            MonsterAttack? baseAttack = null)
        {
            var catalog = SkillsFor(player);
            if (catalog.Projectile("Metadata/Projectiles/DeceleratingProjectilesKitava") is not { } row) return null;
            var shot = new SkillCatalog.MonsterProjectileInfo(row.Id, row.Speed, false,
                catalog.ProjectileContactCells(row.Id) ?? 2);
            return (baseAttack ?? BossKits.AttackFor(player, variety, level, Effect, 0x4000)) with
            {
                Effect = Effect, Projectile = shot, Ranged = true, Range = 45,
                Release = MonsterReleaseFor(player, variety, Effect, catalog.MaxLevelAt(Effect, level), shot),
            };
        }

        internal static ProjectileProfile Flight(ProjectileProfile profile) => profile with
        {
            Legs = _ => new DeceleratingFlight(profile.Speed),
            Pierce = -1, StopOnEnemy = false, Chain = 0, Fork = 0, Split = 0,
        };

        internal sealed class DeceleratingFlight(double speed) : IProjectileLegs
        {
            const int Steps = 8;
            const double FlightSeconds = .9;
            ProjectileVector origin, direction;
            double launchSpeed;
            int step;

            public double Lifetime => FlightSeconds + .3;
            public bool EndsAfterLegs => true;
            public ProjectileLeg First(ProjectileVector from, ProjectileVector aim) => First(from, aim, speed);
            public ProjectileLeg First(ProjectileVector from, ProjectileVector aim, double actualSpeed)
            {
                origin = from;
                direction = (aim - from).Unit;
                launchSpeed = actualSpeed;
                return Next(from, false);
            }

            public ProjectileLeg Next(ProjectileVector from, bool blocked)
            {
                double elapsed = ++step * (FlightSeconds / Steps);
                var target = origin + direction * (launchSpeed * elapsed * (1 - elapsed / (2 * FlightSeconds)));
                return new(target, Math.Max(.1, (target - from).Length * Steps / FlightSeconds));
            }

            public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked) =>
                blocked || step >= Steps ? null : new(Next(from, false));
        }

        sealed class Stationary(uint sourceId, SpawnedMonster source, MonsterAttack attack, (int X, int Y) at, double started)
        {
            public (int X, int Y) At { get; } = at;
            public uint SourceId { get; } = sourceId;
            public SpawnedMonster Source { get; } = source;
            public MonsterAttack Attack { get; } = attack;
            public double Started { get; } = started;
            public int NextContact;
        }

        static readonly RuleTable<GameArea, Dictionary<uint, Stationary>> Blades = new();

        internal static void RemoveOnUnload()
        {
            foreach (var (area, blades) in Blades)
            {
                uint[] ids;
                lock (blades)
                {
                    if (blades.Count == 0) continue;
                    ids = [.. blades.Keys];
                    blades.Clear();
                }
                void Remove(GameArea world)
                {
                    foreach (uint id in ids)
                        world.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id));
                }
                if (area.Driven && !area.Owned) area.Defer(Remove);
                else Remove(area);
            }
        }

        internal static async Task Land(Player player, GameArea area, uint id, SpawnedMonster source,
            MonsterAttack attack, (int X, int Y) at)
        {
            await SendWorldBatch(player, [], admission =>
            {
                if (!ReferenceEquals(player.Area, area) || !MonsterPresent(player, id, source)) return null;
                uint saw = player.TakeObjectId();
                var blob = new BlobWriter().U8(0).U8(0).Positioned(at.X, at.Y);
                new StateMachineData([], 0).Write(blob);
                blob.U8(0).U8(0); // Default Animated rig and no tasks; Timer has no create payload.
                var bytes = new WorldRecordBuilder(player, admission);
                bytes.Create(saw, InstanceEntities.CreateObject(saw, InstanceEntities.ObjectTypeHash(StationaryType), blob.ToArray()));
                bytes.Presentation(saw, InstanceProtocol.EnterWakeZone(saw));
                var blades = Blades.GetOrCreateValue(area);
                lock (blades)
                    blades[saw] = new(id, source, attack with
                    {
                        Projectile = null, AreaRadius = Radius,
                    }, at, AreaTime(player) + Windup);
                return bytes.Build();
            });
        }

        internal static async Task Tick(Player player)
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
            var area = player.Area;
            if (!Blades.TryGetValue(area, out var blades)) return;
            lock (blades)
                if (blades.Count == 0) return;
            var contacts = new List<Stationary>();
            await SendWorldBatch(player, [], admission =>
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
                    || player.PendingTransfer is not null || player.RageRetired || !ReferenceEquals(player.Area, area)) return null;
                double now = AreaTime(player);
                var bytes = new WorldRecordBuilder(player, admission);
                lock (blades)
                {
                    foreach (var (id, blade) in blades.ToArray())
                    {
                        // A runner can begin transferring while another player still sees the blade.
                        if (now >= blade.Started + Duration + .4 || blade.Source.Dead || blade.Source.Life == 0
                            || !ReferenceEquals(area.Monsters.GetValueOrDefault(blade.SourceId), blade.Source))
                        {
                            blades.Remove(id);
                            bytes.Remove(id);
                            continue;
                        }
                        bool pending = false;
                        while (blade.NextContact < (int)Duration * Contacts.Length
                            && now >= blade.Started + blade.NextContact / Contacts.Length + Contacts[blade.NextContact % Contacts.Length])
                        {
                            blade.NextContact++;
                            pending = true;
                        }
                        if (pending && now < blade.Started + Duration) contacts.Add(blade);
                    }
                }
                return bytes.Count == 0 ? null : bytes.Build();
            });
            if (contacts.Count == 0 || !CurrentGameWork || player.Closed || player.LeavingArea
                || !ReferenceEquals(player.Area, area) || player.Instance is not { } instance) return;
            var targets = instance.PlayersSnapshot;
            foreach (var blade in contacts)
                foreach (var target in targets)
                    if (StagedAttack.Eligible(target, instance))
                        await ArenaHazards.Hit(target, blade.SourceId, blade.Source, blade.Attack, at => Dist(at, blade.At) <= Radius,
                            () => StagedAttack.Eligible(target, instance) && MonsterPresent(target, blade.SourceId, blade.Source),
                            actorSource: false);
        }
    }
}
