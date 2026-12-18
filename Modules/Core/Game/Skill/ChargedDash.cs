using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const ushort ChargedDashAction = 0x2d76;
    public const double ChargedDashWaveStep = .03125;
    internal const int MercenaryChargedDash = 9485;
    const int MercenaryChargedDashTicks = 8;
    static readonly RuleTable<Player, ChargedDashChannel> ChargedDashChannels = new();

    public sealed class ChargedDashPath((int X, int Y) origin, int travelPct)
    {
        readonly double reach = Math.Max(0, 60 + 60L * travelPct / 100);
        readonly double budget = Math.Max(0, 90 + 90L * travelPct / 100);
        readonly List<(int X, int Y)> cells = [origin];
        readonly List<(int X, int Y)> wave = [origin];
        double x = origin.X + .5, y = origin.Y + .5;
        double nextSample = 10;
        public double Distance { get; private set; }
        public bool Stopped { get; private set; }
        public (int X, int Y) End => ((int)Math.Floor(x), (int)Math.Floor(y));
        public double Progress => reach > 0 ? Math.Min(1, (Distance + 1e-8) / reach) : 0;

        public void Advance((int X, int Y) aim, double advance, AreaLayout layout,
            IReadOnlySet<(int X, int Y)> barriers)
        {
            if (Stopped || advance <= 0) return;
            double dx = (double)aim.X - origin.X, dy = (double)aim.Y - origin.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length == 0) return;
            dx /= length;
            dy /= length;
            double offsetX = x - origin.X - .5, offsetY = y - origin.Y - .5;
            double along = offsetX * dx + offsetY * dy;
            double remainingRadius = -along + Math.Sqrt(Math.Max(0,
                along * along + reach * reach - offsetX * offsetX - offsetY * offsetY));
            double distance = Math.Max(0, Math.Min(advance, Math.Min(budget - Distance, remainingRadius)));
            Stopped = distance >= Math.Min(budget - Distance, remainingRadius) - 1e-8;
            var desired = ((int)Math.Floor(x + dx * distance), (int)Math.Floor(y + dy * distance));
            var last = End;
            foreach (var cell in ClientPathfinder.Line(last, desired).Skip(1))
            {
                if (cell.X < 0 || cell.Y < 0 || cell.X >= layout.GridW || cell.Y >= layout.GridH
                    || barriers.Contains(cell) || (layout.Sight is { } sight ? sight(cell.X, cell.Y) < 1
                        : !layout.WalkableFor(cell.X, cell.Y, 0)))
                {
                    double safe = (last.X + .5 - x) * dx + (last.Y + .5 - y) * dy;
                    distance = Math.Clamp(safe, 0, distance);
                    Stopped = true;
                    break;
                }
                cells.Add(cell);
                last = cell;
            }
            while (nextSample <= Distance + distance)
            {
                double step = nextSample - Distance;
                wave.Add(((int)Math.Floor(x + dx * step), (int)Math.Floor(y + dy * step)));
                nextSample += 10;
            }
            x += dx * distance;
            y += dy * distance;
            Distance += distance;
        }

        // Releasing copies the recorded contacts. Only a projection that has stopped records its unsampled endpoint.
        public (int X, int Y)[] WavePoints() => Stopped && wave[^1] != End ? [.. wave, End] : [.. wave];

        internal (int X, int Y) Landing(AreaLayout layout, IReadOnlySet<(int X, int Y)> barriers,
            IReadOnlyList<ClientPathfinder.Blocker> blockers, int size = LivingCollision.PlayerSize)
        {
            for (int i = cells.Count - 1; i > 0; i--)
            {
                var cell = cells[i];
                if (layout.WalkableFor(cell.X, cell.Y, size)
                    && !barriers.Contains(cell) && !ClientPathfinder.ObjectBlocks(blockers, cell.X, cell.Y, size + 1, size + 4))
                    return cell;
            }
            return origin;
        }
    }

    sealed class ChargedDashChannel(SupportedGem source, ushort skill, ushort sequence, int action, int generation,
        int areaEpoch, int interruption, double at, (int X, int Y) origin, (int X, int Y) aim, int travelPct, SkillCriticalRoll? criticalRoll)
    {
        public SupportedGem Source { get; } = source;
        public ushort Skill { get; } = skill;
        public ushort Sequence { get; } = sequence;
        public int Action { get; } = action;
        public int Generation { get; } = generation;
        public int AreaEpoch { get; } = areaEpoch;
        public int Interruption { get; } = interruption;
        public ChargedDashPath Path { get; } = new(origin, travelPct);
        public SkillCriticalRoll? CriticalRoll { get; } = criticalRoll;
        public (int X, int Y) Aim = aim;
        public (int X, int Y)? Landing;
        public double At = at, StageDistance;
        public int PaidSteps, Stages = 1;
    }

    readonly record struct ChargedDashWavePath((int X, int Y)[] Points, double Progress, bool Stopped, int Stages);

    static bool IsChargedDash(Player player, int effect) => SkillsFor(player).ActionHash(effect) == ChargedDashAction
        && SkillsFor(player).EffectId(effect) is "ChargedDash" or "ChargedDashAltX";

    static ChargedDashChannel? CurrentChargedDash(Player player) =>
        ChargedDashChannels.TryGetValue(player, out var state) && state.Generation == player.ChannelGeneration
            && state.Skill == player.ChannelSkill && state.Action == player.ActionCount ? state : null;

    static void BeginChargedDash(Player player, SupportedGem source, ushort skill, ushort sequence, int action,
        int generation, (int X, int Y) from, (int X, int Y) aim, double at, SkillCriticalRoll? criticalRoll)
    {
        int travel = ActorScale.Saturate((long)source.Stats.GetValueOrDefault(Stat.SkillTravelDistancePlusPct)
            + CharacterPlayerStats(player).GetValueOrDefault(Stat.SkillTravelDistancePlusPct));
        ChargedDashChannels.AddOrUpdate(player, new(source, skill, sequence, action, generation, player.ProjectileEpoch,
            player.ActionInterruptionGeneration, at, from, aim, travel, criticalRoll));
    }

    static void AdvanceChargedDash(Player player, ChargedDashChannel dash, double at)
    {
        if (at <= dash.At) return;
        var stats = dash.Source.Stats;
        dash.Path.Advance(dash.Aim, (at - dash.At) * player.Walk.Speed * ChargedDashMovement(stats), player.Layout, player.Barrier);
        dash.At = at;
    }

    static double ChargedDashMovement(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(0, (1 + stats.GetValueOrDefault(Stat.ChargedDashMovementSpeedPlusPctFinal) / 100d)
            * (1 + stats.GetValueOrDefault(Stat.ChargedDashSkillInherentMovementSpeedPlusPctFinal) / 100d));

    static bool AimChargedDash(Player player, (int X, int Y) aim, double at)
    {
        if (!ChargedDashChannels.TryGetValue(player, out _)) return false;
        lock (LevelUpdatesFor(player).Gate)
        {
            var dash = CurrentChargedDash(player);
            if (dash is null || dash.Aim == aim) return false;
            AdvanceChargedDash(player, dash, at);
            dash.Aim = aim;
            return true;
        }
    }

    static void StepChargedDash(Player player, ChargedDashChannel dash, double now, double focusedMore)
    {
        ChargedDashWavePath wave;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!ReferenceEquals(CurrentChargedDash(player), dash)) return;
            bool wasStopped = dash.Path.Stopped;
            AdvanceChargedDash(player, dash, now);
            if (!wasStopped && dash.Path.Distance > dash.StageDistance) dash.Stages++;
            dash.StageDistance = dash.Path.Distance;
            if ((++dash.PaidSteps & 1) != 0) return;
            wave = CaptureChargedDashWave(dash);
        }
        _ = ChargedDashWave(player, dash, wave, now, false, focusedMore);
    }

    static void RetireChargedDashLocked(Player player, int generation)
    {
        if (ChargedDashChannels.TryGetValue(player, out var dash) && dash.Generation == generation)
            ChargedDashChannels.Remove(player);
    }

    // EndChannel holds the combat mutation gate until the release and channel generation are committed.
    static (int X, int Y)? ReleaseChargedDashLocked(Player player, double at)
    {
        if (CurrentChargedDash(player) is not { } dash) return null;
        ChargedDashChannels.Remove(player);
        double now = ProjectileWorldTime(player);
        at = Math.Max(at, now);
        if (!player.ProjectileActive(dash.AreaEpoch) || player.PlayerLife == 0) return null;
        if (!ChargedDashWaveCurrent(player, dash) || PlayerActionBlocked(player, at, now))
            return dash.Landing = player.Walk.Position(at);
        AdvanceChargedDash(player, dash, at);
        var landing = SkillsFor(player).IsMovement(dash.Source.Effect)
            ? dash.Path.Landing(player.Layout, player.Barrier, player.Blockers)
            : player.Walk.Position(at);
        player.Walk.TeleportForSkill(landing.X, landing.Y, at);
        dash.Landing = landing;
        int focus = dash.Source.Stats.GetValueOrDefault(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct);
        double startedAt = player.PaidChannel?.StartedAt ?? dash.At;
        _ = ChargedDashWave(player, dash, CaptureChargedDashWave(dash), at, true, FocusedChannelMore(at - startedAt, focus));
        return landing;
    }

    static ChargedDashWavePath CaptureChargedDashWave(ChargedDashChannel dash) =>
        new(dash.Path.WavePoints(), dash.Path.Progress, dash.Path.Stopped, dash.Stages);

    static void StartChargedDashWave(Player player, ChargedDashChannel dash, double at)
    {
        ChargedDashWavePath wave;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!ReferenceEquals(CurrentChargedDash(player), dash)) return;
            wave = CaptureChargedDashWave(dash);
        }
        _ = ChargedDashWave(player, dash, wave, at, false, 1);
    }

    static bool ChargedDashWaveCurrent(Player player, ChargedDashChannel dash) => CurrentGameWork
        && player.ProjectileActive(dash.AreaEpoch) && player.PlayerLife > 0 && !player.RageRetired
        && player.ActionInterruptionGeneration == dash.Interruption
        && SameTriggerSource(dash.Source, SupportedSkill(player, dash.Skill))
        && GemSkillInstanceDisabled(player, dash.Source.Effect, dash.Skill) is null;

    public static int ChargedDashRadius(double progress, int scale, int finalBonus) =>
        (int)((long)(14 + finalBonus + (int)(12 * Math.Clamp(progress, 0, 1))) * scale / 100);

    public static (double Hit, double Ailment) ChargedDashDamage(IReadOnlyDictionary<uint, int> stats,
        bool release, bool stopped, int stages)
    {
        if (release)
        {
            double scale = Math.Max(0, 1 + stats.GetValueOrDefault(Stat.ChargedDashDamagePlusPctFinal) / 100d
                + stages * (stats.GetValueOrDefault(Stat.ChargedDashDamagePlusPctFinalPerStack) / 100d));
            return (scale, 1);
        }
        return (stopped ? Math.Max(0, 1 + stats.GetValueOrDefault(Stat.ChargedDashChannellingDamageAtFullStacksPlusPctFinal) / 100d) : 1, 1);
    }

    static async Task ChargedDashWave(Player player, ChargedDashChannel dash, ChargedDashWavePath wave,
        double start, bool release, double focusedMore)
    {
        try
        {
            var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == dash.Skill);
            if (gem.Name is null || !ChargedDashWaveCurrent(player, dash)) return;
            var points = wave.Points;
            var (hitMore, hitAndAilmentMore) = ChargedDashDamage(dash.Source.Stats, release, wave.Stopped, wave.Stages);
            var stats = SkillAreaStats(player, dash.Source.Stats, gem.Effect);
            int scale = 100 + SkillArea.RadiusPercent(stats.GetValueOrDefault, spell: false);
            int final = stats.GetValueOrDefault(Stat.ChargedDashAreaOfEffectRadiusPlusOfFinalExplosion);
            if (release) final += 5;
            var rolledCrit = dash.CriticalRoll is { Forced: true } guaranteed
                ? guaranteed : CaptureSkillCriticalRoll(player, dash.Skill);
            var hit = new HashSet<uint>();
            for (int i = 0; i < points.Length; i++)
            {
                double wait = start + ChargedDashWaveStep * i - AreaTime(player);
                if (wait > 0) await AreaDelay(player, wait);
                await WhilePaused(player);
                if (!ChargedDashWaveCurrent(player, dash)) return;
                var centre = points[i];
                int radius = ChargedDashRadius(wave.Progress, scale, i == points.Length - 1 ? final : 0);
                if (radius <= 0) continue;
                await AreaSkillHitForUse(RuthlessUse.None, player, dash.Skill, gem, centre, centre, immediate: true,
                    sequence: dash.Sequence, damageMore: hitMore * focusedMore, hitAndAilmentMore: hitAndAilmentMore,
                    criticalRoll: rolledCrit, radiusOverride: radius, once: hit, triggeredCurrent: () => ChargedDashWaveCurrent(player, dash),
                    targetFilter: (id, at) => player.Area.Monsters.TryGetValue(id, out var m) && !m.WorldHidden
                        && (player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(centre, at, sight, 1)),
                    allowMeleeSplash: false, nearbyOnly: true);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    static async Task RunMercenaryChargedDash(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double interval, (int X, int Y) origin, (int X, int Y) aim)
    {
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryChargedDash, monster.Level).Stats;
        var effects = monster.Effects;
        int Get(uint key) => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + effects[key]);
        var path = new ChargedDashPath(origin, Get(Stat.SkillTravelDistancePlusPct));
        double speed = monster.Walk.Speed * DamageFactor(Get(Stat.ChargedDashMovementSpeedPlusPctFinal))
            * DamageFactor(Get(Stat.ChargedDashSkillInherentMovementSpeedPlusPctFinal));
        int scale = 100 + SkillArea.RadiusPercent(Get, spell: false);
        int stages = 1;
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, monster, action);
        System.Diagnostics.Debug.Assert(stats.GetValueOrDefault(Stat.ChargedDashDamagePlusPctFinalPerStack) > 0
            && stats.GetValueOrDefault(Stat.ChargedDashChannellingDamageAtFullStacksPlusPctFinal) > 0);

        // shortcut: use a straight aim and an eight-tick hold limit until the mercenary AI can steer and choose when to release.
        await Wave(startedAt, release: false);
        for (int tick = 1; tick <= MercenaryChargedDashTicks; tick++)
        {
            double at = startedAt + tick * interval;
            if (!await WaitMonsterActionTime(player, id, monster, action, at) || !Current()) return;
            double previous = path.Distance;
            path.Advance(aim, interval * speed, player.Layout, player.Barrier);
            if (path.Distance > previous) stages++;
            if ((tick & 1) != 0) continue;
            await Wave(at, release: false);
            if (path.Stopped) break;
        }
        if (!await SendMonsterAction(player, id, monster, action, () =>
        {
            if (!Current()) return null;
            double now = AreaTime(player);
            var landing = path.Landing(player.Layout, player.Barrier, player.Blockers, Math.Max(0, LivingCollision.Size(monster)));
            monster.Walk.Teleport(landing.X, landing.Y, now);
            monster.BusyUntil = now + interval + player.LockstepActionTail;
            return [.. InstanceProtocol.ChannelFinished(id, sequence), .. InstanceProtocol.Teleport(id, landing.X, landing.Y,
                worldZ: InstanceProtocol.FollowTerrainZ)];
        })) return;
        await Wave(AreaTime(player), release: true);

        async Task Wave(double at, bool release)
        {
            var points = path.WavePoints();
            var (hitMore, hitAndAilmentMore) = ChargedDashDamage(stats, release, path.Stopped, stages);
            var pulse = attack with { Damage = attack.Damage.Scale(hitMore * hitAndAilmentMore) };
            int final = Get(Stat.ChargedDashAreaOfEffectRadiusPlusOfFinalExplosion) + (release ? 5 : 0);
            var struck = new HashSet<uint>();
            for (int i = 0; i < points.Length; i++)
            {
                if (!await WaitMonsterActionTime(player, id, monster, action, at + i * ChargedDashWaveStep) || !Current()) return;
                var centre = points[i];
                int radius = ChargedDashRadius(path.Progress, scale, i == points.Length - 1 ? final : 0);
                if (radius <= 0) continue;
                foreach (var peer in AreaPlayers(player).ToArray())
                    await MonsterPeerAreaHit(peer, area, id, monster, pulse, centre, radius, sequence, hitOnce: struck,
                        coverage: target => player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(centre, target, sight, 1),
                        current: Current);
            }
        }
    }

    // Both variants use the client's ChargedDashAim action, which can relocate the local actor on release.
    // Follow the finish with the authoritative landing in the same record so both variants agree with the server.
    internal static byte[] ChannelFinishedRecord(Player player, ushort sequence, (int X, int Y)? landing) => landing is { } at
        ? [.. InstanceProtocol.ChannelFinished(player.Id, sequence), .. InstanceProtocol.Teleport(player.Id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ)]
        : InstanceProtocol.ChannelFinished(player.Id, sequence);
}
