using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const ushort IceTrapActionSequence = ushort.MaxValue;
    const double IceTrapRuneInterval = .2;
    const int MercenaryIceTrapEffect = 5179;

    sealed record IceTrapRunes(bool Hollow, int CentreRadius, int FirstRadius, int SecondRadius, float Distance);

    static readonly RuleTable<PlacedSkills.Placed, IceTrapRunes> IceTrapLayouts = new();

    static IceTrapRunes? CaptureIceTrap(string? effect, Dictionary<uint, int> payload,
        IReadOnlyDictionary<uint, int> areaStats)
    {
        if (effect is not ("IceTrap" or "IceTrapAltX")) return null;
        bool hollow = effect == "IceTrapAltX";
        return CaptureIceTrapRunes(payload, areaStats.GetValueOrDefault, hollow);
    }

    static IceTrapRunes CaptureIceTrapRunes(Dictionary<uint, int> payload, Func<uint, int> area, bool hollow)
    {
        int Radius(int baseRadius) => SkillArea.Radius(baseRadius, area, spell: true);
        int main = payload.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadius);
        int secondary = Radius(payload.GetValueOrDefault(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius));
        int tertiary = hollow ? 0 : Radius(payload.GetValueOrDefault(Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius));
        payload[Stat.SkillBehaviourVariation] = hollow ? 1 : 0;
        payload[Stat.ActiveSkillSecondaryAreaOfEffectRadius] = secondary;
        if (!hollow) payload[Stat.ActiveSkillTertiaryAreaOfEffectRadius] = tertiary;
        // TrapIceRune's ring offset (3.29.3c 0x141c5fbd0) adds half the first ring's radius to the scaled 18 cells.
        int first = hollow ? main : secondary;
        return new(hollow, main, first, hollow ? secondary : tertiary, Radius(18) + first * .5f);
    }

    static float IceTrapAngle(uint id)
    {
        // The detached TrapIceRune action uses child index 2.
        var random = new AnimationVariantSelector.NativeRandom([IceTrapActionSequence, 2, 0, id]);
        return random.Range(0, BitConverter.Int32BitsToSingle(0x40c90fd0));
    }

    static List<(int X, int Y)> IceTrapRing(Player player, (int X, int Y) at, float direction, float distance)
    {
        var points = new List<(int X, int Y)>(4);
        var sight = player.Layout.Sight;
        for (int i = 0; i < 4; i++, direction += MathF.PI / 2)
        {
            var point = (at.X + (int)(MathF.Sin(direction) * distance), at.Y - (int)(MathF.Cos(direction) * distance));
            if (sight is null || !ClientPathfinder.LineBelow(point, at, sight, 1)) points.Add(point);
        }
        return points;
    }

    static void QueueSpectreIceRunes(Player player, GolemState.Golem spectre, GolemState.Ability ability,
        MonsterPlacedObjects.Trap trap, double now)
    {
        var stats = MergeSkillStats(spectre.Monster.Effects.Stats, ability.Stats);
        int Radius(int basis) => SkillArea.Radius(basis, stats.GetValueOrDefault, spell: true);
        int first = GolemStat(ability.Stats, Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius);
        int second = GolemStat(ability.Stats, Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius);
        System.Diagnostics.Debug.Assert(first == 9 && second == 6);
        float angle = IceTrapAngle(trap.Id);
        float distance = Radius(18) + Radius(first) * .5f;
        QueueRing(1, angle, Radius(first));
        QueueRing(2, angle + MathF.PI / 4, Radius(second));

        void QueueRing(int wave, float direction, int radius)
        {
            if (radius <= 0) return;
            double due = now + wave * IceTrapRuneInterval;
            foreach (var point in IceTrapRing(player, trap.At, direction, distance))
                spectre.Pulses.Add(new(ability with { Radius = radius }, point, due, 1, Once: true) { Next = due });
        }
    }

    public static void ReleaseCompanionIceTrap(ProjectileSession session, uint id, (int X, int Y) at, double now,
        Func<uint, int> get, Func<bool> current, Action<(int X, int Y), int, double> hit)
    {
        var player = session.Player;
        int Radius(uint stat) => SkillArea.Radius(get(stat), get, spell: true);
        int centre = Radius(Stat.ActiveSkillBaseAreaOfEffectRadius);
        int first = Radius(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius);
        int second = Radius(Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius);
        if (centre > 0) hit(at, centre, now);
        float angle = IceTrapAngle(id);
        float distance = SkillArea.Radius(18, get, spell: true) + first * .5f;
        long start = session.Runtime.Now;
        Queue(1, angle, first);
        Queue(2, angle + MathF.PI / 4, second);

        void Queue(int wave, float direction, int radius)
        {
            if (radius <= 0) return;
            var points = IceTrapRing(player, at, direction, distance);
            session.ScheduleContact(start + ProjectileRuntime.Time(wave * IceTrapRuneInterval), current, () =>
            {
                double when = ProjectileWorldTime(player);
                foreach (var point in points) hit(point, radius, when);
            });
        }
    }

    static void ReleaseIceTrap(Player player, PlacedSkills.Placed placed, IceTrapRunes runes,
        double now, double more, bool currentSkill, bool spellDamage)
    {
        var critical = currentSkill ? CaptureSkillCriticalRoll(player, placed.Skill) : null;
        void Hit((int X, int Y) point, int radius, double at, int wave)
        {
            if (radius <= 0) return;
            PlacedAreaDamageLocked(player, placed, point, radius, at, more, currentSkill, spellDamage,
                sharedCritical: critical);
            if (ServerTrace.Skills)
                Console.WriteLine($"[gateway] ice trap rune 0x{placed.Id:x} {wave} centre={point.X},{point.Y} "
                    + $"radius={radius} offset-ms={wave * IceTrapRuneInterval * 1000:0}");
        }

        if (!runes.Hollow) Hit(placed.At, runes.CentreRadius, now, 0);
        if (!currentSkill) return;

        var session = ProjectilesFor(player);
        var runtime = session.Runtime;
        long start = runtime.Now;
        float angle = IceTrapAngle(placed.Id);
        ScheduleRing(1, angle, runes.FirstRadius);
        ScheduleRing(2, angle + MathF.PI / 4, runes.SecondRadius);

        void ScheduleRing(int wave, float direction, int radius)
        {
            if (radius <= 0) return;
            var points = IceTrapRing(player, placed.At, direction, runes.Distance);
            if (points.Count == 0) return;
            runtime.Schedule(start + ProjectileRuntime.Time(wave * IceTrapRuneInterval), () =>
            {
                if (!session.Active || player.PlayerLife == 0
                    || !GemSourceLifetimeCurrentLocked(player, placed.Skill, placed.Effect, placed.Source)) return;
                double at = runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                foreach (var point in points) Hit(point, radius, at, wave);
            });
        }
    }

    static IceTrapRunes MonsterIceTrapRunes(SpawnedMonster source, Dictionary<uint, int> payload)
    {
        var effects = source.Effects;
        // The proxy's base stats are left intact; only the resolved radii and its radius modifier are updated.
        int Get(uint key) => ActorScale.Saturate((long)payload.GetValueOrDefault(key) + effects[key]);
        payload[Stat.ActiveSkillAreaOfEffectRadius] = SkillArea.Radius(
            payload.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: true);
        payload[Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal] = SkillArea.RadiusPercent(Get, spell: true);
        return CaptureIceTrapRunes(payload, Get, hollow: false);
    }

    static void StartMonsterIceTrap(Player player, MonsterPlacedObjects.Trap trap, IceTrapRunes runes, ushort sequence)
    {
        using var mutation = ProjectileMutation(player);
        var area = player.Area;
        var session = ProjectilesFor(player);
        var runtime = session.Runtime;
        long start = runtime.Now;
        bool Current() => session.Active && ReferenceEquals(player.Area, area)
            && ReferenceEquals(area.Monsters.GetValueOrDefault(trap.Owner), trap.Monster)
            && (!trap.Monster.Dead || trap.Monster.Effects[Stat.KillTrapsMinesAndTotemsOnDeath] == 0);
        float angle = IceTrapAngle(trap.Id);
        Schedule(0, [trap.At], runes.CentreRadius);
        Schedule(1, IceTrapRing(player, trap.At, angle, runes.Distance), runes.FirstRadius);
        Schedule(2, IceTrapRing(player, trap.At, angle + MathF.PI / 4, runes.Distance), runes.SecondRadius);

        void Schedule(int wave, IReadOnlyList<(int X, int Y)> points, int radius)
        {
            if (points.Count == 0 || radius <= 0) return;
            runtime.Schedule(start + ProjectileRuntime.Time(wave * IceTrapRuneInterval), () =>
            {
                if (!Current()) return;
                var peers = AreaPlayers(player).ToArray();
                session.Enqueue(async () =>
                {
                    foreach (var point in points)
                        await Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, trap.Owner,
                            trap.Monster, trap.Payload, point, radius, sequence, current: Current)));
                });
            });
        }
    }
}
