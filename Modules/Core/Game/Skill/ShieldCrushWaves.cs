public static partial class Game
{
    static IEnumerable<(uint Id, (int X, int Y) Position)> EncounterCombatTargets(IEnumerable<Player> peers,
        GameArea area, SpawnedMonster source, double now)
    {
        foreach (var peer in peers)
        {
            if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Area, area) || !source.CanFight(peer)
                || peer.PlayerLife == 0 || InGracePeriod(peer)) continue;
            yield return (peer.Id, peer.Walk.Position(now));
            foreach (var golem in peer.Golems.All.Values.Concat(peer.Reservations.Fighters.Values).Concat(peer.Summons.Fighters.Values))
                if (!golem.Monster.Dead && golem.Monster.Life > 0) yield return (golem.Id, golem.Monster.Walk.Position(now));
            if (DarkEffigies.TryGetValue(peer, out var effigy) && DarkEffigyCurrent(effigy, now))
                yield return (effigy.Id, effigy.Body.Walk.Position(now));
            if (peer.Companion is { } comp && CompanionAliveInArea(peer, comp))
                yield return (comp.EntityId, comp.Monster.Walk.Position(now));
            foreach (var totem in peer.Totems.All)
                if (totem.Alive(now)) yield return (totem.Id, totem.At);
        }
    }

    const int MercenaryShieldCrushEffect = 12019;

    static async Task ReleaseMercenaryShieldCrush(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double seconds, (int X, int Y) from, (int X, int Y) aim)
    {
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryShieldCrushEffect, monster.Level).Stats;
        int Get(uint key) => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + monster.Effects[key]);
        var waves = ShieldCrushWaves.At(from, aim, Get, monster.Effects.AreaScaleFactor);
        var variety = monster.Variety;
        var clip = variety?.AnimatedObject is string ao
            ? Animations.ActAnimationEvents(ao, SkillAnimations.StanceName(variety.Weapons), "ShieldBash", "wave") : null;
        var use = new ShieldCrushUse(waves, reversed: false, startedAt, seconds, clip);
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, monster, action);
        // shortcut: rigs without named wave events share the stance contact, use recorded wave frames when available.
        double fallback = attack.Release?.Fraction ?? StanceContact(player, monster, attack, sequence) ?? .5;
        System.Diagnostics.Debug.Assert(waves.SideRadius > 0 && waves.CentreRadius >= waves.SideRadius);
        do
        {
            double due = startedAt + seconds * use.Fraction(fallback);
            if (!await WaitMonsterActionTime(player, id, monster, action, due)) return;
            var peers = AreaPlayers(player).Where(peer => !peer.Paused && peer.Connection.PlayerSent).ToArray();
            var targets = new HashSet<uint>();
            int radius = use.Phase == 1 ? waves.CentreRadius : waves.SideRadius;
            int allowance = LivingCollision.PlayerSize;
            await SendWorldBatch(player, [], _ =>
            {
                if (!Current()) return null;
                double now = AreaTime(player);
                foreach (var (target, at) in EncounterCombatTargets(peers, area, monster, now).DistinctBy(t => t.Id))
                {
                    int body = area.Monsters.TryGetValue(target, out var actor)
                        ? Math.Max(0, LivingCollision.Size(actor)) : LivingCollision.PlayerSize;
                    if (MeleeArcSight(player, from, at) && use.Includes(target, at, body))
                    {
                        targets.Add(target);
                        allowance = Math.Max(allowance, body);
                    }
                }
                return null;
            });
            if (targets.Count == 0) continue;
            var hit = attack with { AreaRadius = radius };
            var struck = new HashSet<uint>();
            foreach (var peer in peers)
                await MonsterPeerAreaHit(peer, area, id, monster, hit, waves.Origin, radius + allowance, sequence,
                    hitOnce: struck, coverage: at => MeleeArcSight(player, from, at), current: Current, targets: targets);
        } while (use.TryAdvance());
    }
}

public readonly record struct ShieldCrushWaves((int X, int Y) Origin, double FacingX, double FacingY, int SideRadius, int CentreRadius)
{
    public const ushort Action = 0x0ee3;
    const int BaseRadius = 29;
    const int InnerRadius = 8;
    const double SinThirty = 0.5;
    const double CosThirty = 0.8660254037844386;

    public static ShieldCrushWaves At((int X, int Y) from, (int X, int Y) aim, Func<uint, int> get, double radiusMore)
    {
        var (x, y) = GroundSlamWave.Direction(from, aim);
        var origin = (from.X - (int)Math.Round(x * InnerRadius), from.Y - (int)Math.Round(y * InnerRadius));
        double centreArea = 2 * Math.Max(0, 1 + get(Stat.ShieldCrushHelmetEnchantmentAoePlusPctFinal) / 100d);
        return new(origin, x, y,
            (int)Math.Round(SkillArea.Radius(BaseRadius, get, spell: false) * radiusMore),
            (int)Math.Round(SkillArea.Radius(BaseRadius, get, spell: false, areaMore: centreArea) * radiusMore));
    }

    public bool Covers(int wave, bool reversed, (int X, int Y) target, int body)
    {
        double dx = target.X - Origin.X, dy = target.Y - Origin.Y;
        double squared = dx * dx + dy * dy;
        double inner = Math.Max(0, InnerRadius - body);
        int radius = wave == 1 ? CentreRadius : SideRadius;
        double outer = radius + body;
        if (radius <= 0 || squared < inner * inner || squared > outer * outer) return false;

        double forward = dx * FacingX + dy * FacingY;
        double across = -dx * FacingY + dy * FacingX;
        if (wave != 1)
        {
            double sine = (wave == 0) != reversed ? SinThirty : -SinThirty;
            (forward, across) = (forward * CosThirty + across * sine, across * CosThirty - forward * sine);
        }
        return forward * SinThirty - Math.Abs(across) * CosThirty + body + .5 >= 0;
    }
}

internal sealed class ShieldCrushUse(ShieldCrushWaves waves, bool reversed, double start, double attackSeconds,
    (string Name, int LengthMs, IReadOnlyList<int> Times)? animation)
{
    internal ShieldCrushWaves Waves { get; } = waves;
    internal int Phase { get; private set; }
    internal string? Clip => animation?.Name;
    internal bool FortificationGranted;
    internal bool RageGranted;
    readonly HashSet<uint> _firstSideTargets = [];

    internal double Fraction(double fallback) => animation is { Times.Count: 3 } clip
        ? (double)clip.Times[Phase] / clip.LengthMs : fallback;

    internal double DueAt => start + attackSeconds * Fraction(0);

    internal bool TryAdvance()
    {
        if (Phase == 2) return false;
        Phase++;
        return true;
    }

    internal bool Includes(uint id, (int X, int Y) target, int body)
    {
        if (Phase == 2 && _firstSideTargets.Contains(id) || !Waves.Covers(Phase, reversed, target, body)) return false;
        if (Phase == 0) _firstSideTargets.Add(id);
        return true;
    }
}
