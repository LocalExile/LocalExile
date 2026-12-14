using GameServer.Core;
using GameServer.Core.World;
using static Game;

internal static class MonsterDirectedAttacks
{
    internal const int ArchitectSawblades = 8603;
    internal const double ArchitectBloodBeamWindup = .5205;
    internal const int ArchitectBloodBeam = 9591;
    internal const int BeastCleave = 7307;
    internal const int DjinnWaterBeam = 11694;
    internal const int DoubleSlashBloodwing = 5949;

    internal static bool UsesCastTime(int effect) => effect is BeastCleave or ArchitectSawblades or ArchitectBloodBeam or DjinnWaterBeam;
    internal static bool Handles(int effect) => effect == DoubleSlashBloodwing || UsesCastTime(effect);

    internal static async Task Run(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
    {
        if (attack.Effect == DoubleSlashBloodwing)
        {
            if (monster.Variety is not { } variety) return;
            var waves = LacerateWaves.At(origin, aim, (int)(attack.AreaRadius * monster.Effects.AreaScaleFactor), 60);
            var clip = SkillsFor(player).MonsterContact(variety.Id, "DoubleSlashMainhand", sequence);
            // Keep the original facing, but check who is inside each wave at its own contact.
            for (int phase = 0; phase < 2; phase++)
            {
                double fraction = clip is { LengthMs: > 0, Contacts: [_, _] }
                    ? (double)clip.Contacts[phase].Ms / clip.LengthMs : phase == 0 ? .3 : 2d / 3;
                if (!await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * fraction)) return;
                await HitTargets(point => waves.Covers(phase, point, body: 1));
            }
            return;
        }
        if (attack.Effect == ArchitectBloodBeam)
        {
            await BloodBeam(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect == ArchitectSawblades)
        {
            await ReleaseArchitectSawblades(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        bool beam = attack.Effect == DjinnWaterBeam;
        double dx = aim.X - origin.X, dy = aim.Y - origin.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length <= 0) return;
        dx /= length;
        dy /= length;
        double scale = monster.Effects.AreaScaleFactor;
        bool Inside((int X, int Y) point)
        {
            double x = point.X - origin.X, y = point.Y - origin.Y;
            double along = x * dx + y * dy;
            if (along < 0) return false;
            return beam ? along <= 85 * scale && Math.Abs(x * dy - y * dx) <= 5 * scale
                : x * x + y * y <= 15 * scale * (15 * scale);
        }

        // The djinn's three waterjet_01 contact keys, relative to its 3-second base cast.
        double[] fractions = beam ? [1.495 / 3, 1.795 / 3, 2.108 / 3] : [0.5];
        foreach (double fraction in fractions)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * fraction)) return;
            await HitTargets(Inside);
        }

        Task HitTargets(Func<(int X, int Y), bool> covers)
        {
            var peers = player.Instance.Presence.PlayersExcept(player.Id);
            return Task.WhenAll(peers.Prepend(player)
                .Where(target => !target.Closed && !target.LeavingArea && ReferenceEquals(target.Instance, player.Instance))
                .Select(target => ArenaHazards.Hit(target, id, monster, attack, covers,
                    () => MonsterActionCurrent(player, id, monster, action))));
        }
    }

    static async Task BloodBeam(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim)
    {
        var direction = GroundSlamWave.Direction(origin, aim);
        if (direction == default) return;
        var stats = GolemData.Skill(SkillsFor(player), ArchitectBloodBeam, monster.Level).Stats;
        double seconds = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        double release = startsAt + duration * ArchitectBloodBeamWindup / (ArchitectBloodBeamWindup + seconds);
        double ends = release + seconds;
        monster.BusyUntil = Math.Max(monster.BusyUntil, ends + player.LockstepActionTail);
        var instance = player.Instance;
        double length = attack.AreaRadius * monster.Effects.AreaScaleFactor, halfWidth = 4 * monster.Effects.AreaScaleFactor;
        bool Current() => MonsterActionCurrent(player, id, monster, action);
        bool Inside((int X, int Y) point)
        {
            double x = point.X - origin.X, y = point.Y - origin.Y;
            double projection = direction.X * x + direction.Y * y;
            return projection >= 0 && projection <= length && Math.Abs(direction.X * y - direction.Y * x) <= halfWidth;
        }

        double perSecond = stats.GetValueOrDefault(Stat.BasePhysicalDamageToDealPerMinute) / 60d;
        var dot = DamagePacket.Of(DamageType.Physical, perSecond, perSecond);
        var exposures = new Dictionary<uint, ArenaHazards.Exposure>();
        var contacts = new Dictionary<uint, double>();
        for (double tick = release; tick < ends; tick += .05)
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action, tick))
                || AreaTime(player) >= ends) return;
            foreach (var peer in instance.PlayersSnapshot)
            {
                if (!StagedAttack.Eligible(peer, instance)) continue;
                if (!exposures.TryGetValue(peer.Id, out var exposure))
                    exposures[peer.Id] = exposure = new();
                bool Live() => Current() && StagedAttack.Eligible(peer, instance);
                double now = AreaTime(peer);
                await ArenaHazards.Ground(peer, exposure, now,
                    (position, _) => Inside(position) ? dot : DamagePacket.Empty, Live);
                await ArenaHazards.Hit(peer, id, monster, attack, Inside, Live, 1, true, true, target =>
                {
                    if (now < contacts.GetValueOrDefault(target)) return false;
                    contacts[target] = now + .33;
                    return true;
                });
            }
        }
    }

    static async Task ReleaseArchitectSawblades(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (ClientTables.TableOrNull("MoveDaemon")?.Row(32) is not { } path
            || path.Int("__col0") != 33 || path.Int("MonsterVarietiesKeys") != 4837
            || !ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action, startsAt + duration * .6))) return;
        double heading = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        double step = path.Int("__col9") * Math.PI / 180;
        int count = Math.Clamp(path.Int("__col1"), 1, 16);
        for (int blade = 0; blade < count && MonsterActionCurrent(player, id, monster, action); blade++)
            await NapuatziSoulWaves.Launch(player, id, monster, origin, heading + blade * step, path,
                trail: (attack, -1));
    }
}
